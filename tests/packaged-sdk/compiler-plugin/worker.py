#!/usr/bin/env python3
"""Exercise the shipped worker independently of the SDK's future host."""
from contextlib import contextmanager
from io import BytesIO
import os
from pathlib import Path
import struct
import subprocess
import sys


def string(text):
    if text is None:
        return struct.pack(">i", -1)
    encoded = text.encode("utf-8")
    return struct.pack(">i", len(encoded)) + encoded


def read_struct(stream, layout):
    return struct.unpack(layout, stream.read(struct.calcsize(layout)))


def read_string(stream):
    size, = read_struct(stream, ">i")
    return None if size == -1 else stream.read(size).decode("utf-8")


@contextmanager
def start_worker(kotc, cwd, env, log):
    with (cwd / log).open("wb") as error_stream:
        # Worker requests must use their own mode/module, not CLI process options.
        poisoned = env | {"DOTKT_BUILD_KLIB": "1", "DOTKT_DECLARATION_MODULE": " "}
        with subprocess.Popen(["bash", kotc, "--worker"], cwd=cwd, env=poisoned,
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=error_stream) as process:
            try:
                yield process
            finally:
                process.stdin.close()
                try:
                    process.wait(timeout=20)
                except subprocess.TimeoutExpired:
                    process.kill()
                    raise


def compile_request(process, id_, mode, module, args):
    payload = struct.pack(">qB", id_, mode) + string(module) + string(None) + struct.pack(">i", len(args))
    payload += b"".join(map(string, args))
    process.stdin.write(struct.pack(">i", len(payload)) + payload)
    process.stdin.flush()
    size, = read_struct(process.stdout, ">i")
    assert 0 < size < 1 << 20, size  # Fixture replies are small; stray stdout is not a frame.
    frame = BytesIO(process.stdout.read(size))
    actual_id, status, count = read_struct(frame, ">qii")
    assert actual_id == id_, (actual_id, id_)
    diagnostics = []
    for _ in range(count):
        severity, message, code, path = (read_string(frame) for _ in range(4))
        location = None if path is None else (path, *read_struct(frame, ">iiii"))
        diagnostics.append((severity, message, code, location))
    assert not frame.read(1)
    return status, diagnostics


def cli_compile(kotc, cwd, env, args, module, *, metadata=False):
    cli_env = env | {"DOTKT_DECLARATION_MODULE": module}
    if metadata:
        cli_env["DOTKT_BUILD_KLIB"] = "1"
    return subprocess.run(["bash", kotc, *args], cwd=cwd, env=cli_env, capture_output=True, text=True, timeout=60)


def bir_files(path):
    return {file.name: file.read_bytes() for file in path.glob("*.bir.json")}


def main():
    kotc, stdlib, plugin, cwd = map(lambda arg: Path(arg).resolve(), sys.argv[1:])
    cwd.mkdir()
    env = {key: value for key, value in os.environ.items() if key not in
           ("DOTKT_BUILD_KLIB", "DOTKT_DECLARATION_MODULE", "DOTKT_STDLIB_ROWS")}
    (cwd / "Friend.kt").write_text('package dependency\ninternal fun shared(): String = "friend"\n')
    friend = "Worker Friend.klib"
    metadata_args = ["Friend.kt", "-module-name", "Friend", "-classpath", str(stdlib)]
    result = cli_compile(kotc, cwd, env, metadata_args + ["-d", friend], "Friend", metadata=True)
    assert result.returncode == 0, result.stderr
    with start_worker(kotc, cwd, env, "metadata.log") as worker:
        status, diagnostics = compile_request(worker, 7, 1, "Friend", metadata_args + ["-d", "metadata.klib"])
        assert status == 0, diagnostics
        assert (cwd / friend).read_bytes() == (cwd / "metadata.klib").read_bytes()
    assert worker.returncode == 0

    (cwd / "source paths.rsp").write_text('"Definitions.kt"\n"CallSite.kt"\n')
    (cwd / "friend paths.rsp").write_text(f'"{friend}"\n')
    (cwd / "plugin arguments.rsp").write_text(f'"-Xplugin={plugin}"\n-P\n"plugin:dotkt.fixture:answer=worker 雪"\n',
                                              encoding="utf-8")
    (cwd / "Definitions.kt").write_text('''package fixture
class Receiver
@Suppress("NOTHING_TO_INLINE")
inline fun identity(text: String): String = text
''')
    compile_args = ["@source paths.rsp", "-Xdotkt-friend-paths=friend paths.rsp",
                    "-Xdotkt-plugin-arguments=plugin arguments.rsp", "-Xrender-internal-diagnostic-names",
                    "-no-stdlib", "-classpath", os.pathsep.join((str(stdlib), friend)),
                    "-module-name", "KotlinWorker", "-P", "plugin:dotkt:bir-format=json"]
    source_a = 'fun result() = identity(Receiver().generatedAnswer() + dependency.shared())'
    source_b = 'fun result() = identity(dependency.shared() + Receiver().generatedAnswer() + "new")'
    variants = [(source_a, 0), ('fun result( =', 1), ('fun result(): Int = identity("bad")', 1),
                (source_b, 0), (source_a, 0)]
    successful = []
    with start_worker(kotc, cwd, env, "worker.log") as worker:
        for id_, (source, expected) in enumerate(variants, start=1):
            (cwd / "CallSite.kt").write_text(f"package fixture\n{source}\n")
            worker_out, cli_out = f"worker-{id_}", f"cli-{id_}"
            status, diagnostics = compile_request(worker, id_, 0, "Worker:Assembly", compile_args + ["-d", worker_out])
            assert status == expected, diagnostics
            cli = cli_compile(kotc, cwd, env, compile_args + ["-d", cli_out], "Worker:Assembly")
            assert cli.returncode == status, cli.stderr
            if status == 0:
                artifacts = bir_files(cwd / worker_out)
                assert artifacts.keys() == {"Definitions.bir.json", "CallSite.bir.json"}, artifacts.keys()
                assert artifacts == bir_files(cwd / cli_out)
                assert "worker 雪".encode() in artifacts["Definitions.bir.json"]
                successful.append(artifacts)
            else:
                errors = [d for d in diagnostics if d[0] == "ERROR"]
                assert errors and not bir_files(cwd / worker_out), diagnostics
                rendered = []
                for _, message, code, (path, line, column, _, _) in errors:
                    assert Path(path).name == "CallSite.kt" and line == 2 and column > 0, errors
                    location = f"{path}({line},{column})"
                    kind = f"error {code}" if code else "error"
                    rendered.append(f"{location}: {kind}: {' '.join(message.splitlines())}")
                assert rendered == [line for line in cli.stderr.splitlines() if "): error" in line], cli.stderr
    assert worker.returncode == 0
    assert successful[0] == successful[2] and successful[0] != successful[1]
    assert (cwd / "worker.log").read_text().count("dotkt fixture IR pass") == 3

    # A backend I/O failure is not a source error: there is a terminal response and no reuse.
    (cwd / "blocked-output").touch()
    with start_worker(kotc, cwd, env, "failed-worker.log") as worker:
        status, diagnostics = compile_request(worker, 47, 0, "Worker:Assembly", compile_args + ["-d", "blocked-output"])
        assert status == 2 and any(severity == "EXCEPTION" for severity, *_ in diagnostics), diagnostics
        worker.wait(timeout=20)
        assert worker.stdout.read() == b""
    print("serial worker, CLI parity, source error recovery, plugin stdout and terminal error: PASS")


if __name__ == "__main__":
    main()
