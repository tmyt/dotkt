# Private kotc worker protocol

Launch the same kotc distribution with the sole argument `--worker`, with a
working directory fixed for the session. The owning host provides the same
resolved toolchain, JVM settings, reference inputs, and compatible plugin inputs
for its lifetime; it replaces the child when that context changes. An SDK
compiler session reuses a healthy worker by default for SDK-managed compiler
arguments, including declared plugins. It uses a fresh worker per request
when arguments are opaque or when the caller asks to isolate declared plugins.
Ordinary builds continue to use one-shot kotc.
There is no listener, discovery, or protocol negotiation.

Send one compile request at a time and await its response. stdin and stdout are
the binary control streams. Drain stderr separately for unstructured JVM and
plugin logs. The worker redirects Java `System.out` to stderr and detaches
`System.in` before running the compiler. JVM options must not write to stdout,
and plugins must not access the control descriptors directly or inherit them
into subprocesses.

Each frame begins with a signed 32-bit positive payload byte count. All integers
are signed big-endian except the unsigned mode byte. Strings are a signed 32-bit
byte count followed by that many UTF-8 bytes; `-1` represents a null string.

A request payload contains, in order:

1. A 64-bit request ID assigned by the host.
2. A mode byte: `0` emits BIR, `1` emits a metadata KLIB.
3. The nullable declaration module, equivalent to CLI `DOTKT_DECLARATION_MODULE`.
4. The nullable stdlib declaration rows path, equivalent to CLI
   `DOTKT_STDLIB_ROWS` for metadata compilation of the stdlib itself.
5. A 32-bit argument count followed by that many non-null strings. Use the same
   options and response files as in one-shot kotc. Paths, including those in
   response files, use the same resolution rules as the CLI. In particular, the
   request carries the entire module's sources and its own output destination.

A response payload contains, in order:

1. The 64-bit request ID.
2. The 32-bit Kotlin exit status: `0` success, `1` compilation error, other
   values are terminal failures (including `2` for internal error).
3. A 32-bit diagnostic count. Each diagnostic contains the non-null Kotlin
   severity name (e.g. `ERROR`, `WARNING`), non-null message, nullable diagnostic
   ID and nullable path. When the path is present it is followed by four 32-bit
   coordinates (line, column, end line, end column) as reported by Kotlin.

The worker releases compiler state before sending the result. Both success and
compilation error permit another request. The host provides a fresh destination
per request and consumes artifacts only on success; a failure can leave partial
files. Close stdin between requests for normal shutdown. For cancellation or
invalidation during compilation, the host discards the result and terminates
the owned process; there is no concurrent or in-band cancel request. An
internal failure, cancellation reported by the compiler, invalid frame, or
missing response requires retiring the process. The worker never retries a
request.
