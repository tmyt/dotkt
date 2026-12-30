# kotlin/clr — unified build interface.
#
# A THIN ORCHESTRATOR over build helpers in scripts/ and test suites in tests/. This file only sequences
# them and adds incremental file targets.
# The artifact DAG:
#
#   kotc + ilemit/bir2cir/dll2klib ──► stdlib-ref ──┬─► stdlib-klib (frontend KLIB, kotc -classpath)
#                                                 └─► stdlib-rt
#
# Output paths are LOAD-BEARING (dotkt.sh, test runners, and eng/KotlinClr.targets hard-reference
# build/<tool>-bin, build/clr-stdlib*/dll, build/clr-stdlib-frontend-klib) — do not rename them here.
#
#   make help          # this listing (the default goal)
#   make all           # one-shot: toolchain -> stdlib -> pack
#   make -j toolchain  # the independent tools build in parallel
#   make dev SRC=Foo.kt RUN=1

SHELL := /bin/bash
.DEFAULT_GOAL := help

# ---- artifacts -----------------------------------------------------------------------------------
KOTC       := toolchain/kotc/build/install/kotc/bin/kotc
TOOLS      := ilemit bir2cir dll2klib
TOOL_DLLS  := $(foreach t,$(TOOLS),build/$(t)-bin/$(t).dll)
TOOL_DLLS  += build/msbuild-bin/DotKt.Build.dll build/backend-bin/DotKt.Backend.dll
IR_PROJ    := toolchain/ir/DotKt.Ir.csproj
IR_DLL     := toolchain/ir/bin/Release/net10.0/DotKt.Ir.dll
IR_TOOL_DLLS := $(foreach t,$(TOOLS),build/$(t)-bin/DotKt.Ir.dll)
DOTKT_STDLIB_FAMILY ?= net10.0
export DOTKT_STDLIB_FAMILY
STDLIB_BUILD_ROOT := $(if $(filter net10.0,$(DOTKT_STDLIB_FAMILY)),build,build/stdlib-families/$(DOTKT_STDLIB_FAMILY))
FE_KLIB    := $(STDLIB_BUILD_ROOT)/clr-stdlib-frontend-klib/kotlin-stdlib-clr-frontend.klib
STDLIB_REF := $(STDLIB_BUILD_ROOT)/clr-stdlib/dll/DotKt.Private.Stdlib.dll
STDLIB_RT  := $(STDLIB_BUILD_ROOT)/clr-stdlib-rt/dll/DotKt.Stdlib.dll
FEED       := build/nuget-feed

# ---- source sets (prerequisites for incrementality) ----------------------------------------------
KOTC_SRC   := $(shell find toolchain/kotc/src -type f 2>/dev/null) toolchain/kotc/build.gradle.kts settings.gradle.kts
STDLIB_SRC := $(shell find libraries/stdlib \( -name '*.kt' -o -name '*.kt.inc' \) 2>/dev/null)
# Both the shared IR project and the tools still consume sources from the common directories.
tool_src    = $(shell find toolchain/$(1) toolchain/bir-common toolchain/cir-common toolchain/ref-common -name '*.cs' -o -name '*.csproj' 2>/dev/null | grep -vE '/(obj|bin)/')

# ==================================================================================================
# Aggregate targets
# ==================================================================================================
.PHONY: all toolchain kotc $(TOOLS) backend stdlib stdlib-klib stdlib-ref stdlib-rt pack verify-prebuilt-feed verify-prebuilt-tools \
        verify verify-core verify-tests verify-nunit verify-compile-fail verify-test-corpus verify-integration \
        verify-schema verify-sanity verify-lowering verify-msbuild verify-gate-selection verify-packaged-sdk verify-packaged-sdk-shard \
        verify-target-universe verify-csharp14-extension-abi verify-stdlib-upstream verify-stdlib-source-array \
        verify-integration-projects verify-dll2klib \
        dev dll2klib-e2e dll2klib-index-benchmark \
        clean clean-tools clean-stdlib clean-pack help

all: pack ## one-shot: toolchain -> stdlib -> the 5 NuGet packages in build/nuget-feed

toolchain: $(KOTC) $(TOOL_DLLS) ## the compiler toolchain

# ---- individual tools ----------------------------------------------------------------------------
kotc: $(KOTC) ## the Kotlin frontend (FIR/IR -> BIR) launcher, via gradlew installDist

$(KOTC): $(KOTC_SRC)
	./gradlew -q :kotc:installDist
	@touch "$@"

# One rule per .NET tool: build/<t>-bin/<t>.dll from toolchain/<t>/** (plus a phony alias `make <t>`;
# these show up in `make help` via the static line there, not per-target ## comments).
# Git/SourceLink metadata can change without a source mtime changing. Let MSBuild check its full inputs
# before any dependent stdlib fingerprint is taken; standalone pack performs the same incremental builds.
.PHONY: force-dotnet-build
force-dotnet-build:

# Build the shared project once even when `make -j toolchain` starts all three CLI targets.
# The CLI project references copy its output into each self-contained tool directory.
$(IR_DLL): force-dotnet-build $(call tool_src,ir) packaging/DotKt.Versions.props
	dotnet build $(IR_PROJ) -c Release -v q --nologo

define TOOL_RULE
$(1): build/$(1)-bin/$(1).dll
build/$(1)-bin/$(1).dll: force-dotnet-build $$(call tool_src,$(1)) | $(IR_DLL)
	dotnet build toolchain/$(1) -c Release -o build/$(1)-bin -p:BuildProjectReferences=false -v q --nologo
endef
$(foreach t,$(TOOLS),$(eval $(call TOOL_RULE,$(t))))

build/msbuild-bin/DotKt.Build.dll: force-dotnet-build $(call tool_src,msbuild) toolchain/ilemit/SdkAssemblyOptions.cs toolchain/ilemit/AssemblyVersions.cs
	dotnet build toolchain/msbuild -c Release -o build/msbuild-bin -v q --nologo

backend: build/backend-bin/DotKt.Backend.dll ## the SDK's in-process backend

# Compile against the built CLI assemblies; the bridge ships without copies of their dependencies.
build/backend-bin/DotKt.Backend.dll: force-dotnet-build $(call tool_src,backend) | build/bir2cir-bin/bir2cir.dll build/ilemit-bin/ilemit.dll build/msbuild-bin/DotKt.Build.dll
	dotnet build toolchain/backend -c Release -o build/backend-bin -v q --nologo

# ---- stdlib (klib + ref + rt); see CLAUDE.md "Building the CLR stdlib" -----------------------------
# Always consult the complete content fingerprints, including tool inputs absent from Make's source lists.
# The helpers alone decide whether to rebuild; leave artifact timestamps unchanged on a content-stable check.
.PHONY: force-stdlib-check
force-stdlib-check:

stdlib: stdlib-klib stdlib-ref stdlib-rt ## the CLR stdlib: frontend KLIB + reference dll + runtime dll

stdlib-klib: $(FE_KLIB) ## kotlin-stdlib-clr-frontend.klib (kotc -classpath input)
$(FE_KLIB): force-stdlib-check $(STDLIB_REF) $(KOTC) $(STDLIB_SRC) scripts/build-stdlib-klib.sh scripts/lib.sh $(call tool_src,dll2klib) \
               | build/dll2klib-bin/dll2klib.dll
	SCRIPT_NAME=make bash -c 'source scripts/lib.sh; need_fe_klib'

# Keep tool outputs order-only: they must be current before the content check, but mtimes are not a rebuild signal.
stdlib-ref: $(STDLIB_REF) ## DotKt.Private.Stdlib.dll (compile-time @Clr metadata; bir2cir's --ref)
$(STDLIB_REF): force-stdlib-check $(KOTC) $(STDLIB_SRC) scripts/build-stdlib-ref.sh scripts/lib.sh \
               $(call tool_src,bir2cir) $(call tool_src,ilemit) $(call tool_src,dll2klib) \
               | build/bir2cir-bin/bir2cir.dll build/ilemit-bin/ilemit.dll build/dll2klib-bin/dll2klib.dll
	SCRIPT_NAME=make bash -c 'source scripts/lib.sh; need_stdlib_ref'
	@test -f "$@" || { echo "make: stdlib-ref did not produce $@ (see build/clr-stdlib/*.err)"; exit 1; }

stdlib-rt: $(STDLIB_RT) ## DotKt.Stdlib.dll (the shipping runtime assembly)
# The script exits 0 on success / nonzero on real failure (the old final-error-grep footgun — exit 1
# exactly when the build was CLEAN — is fixed, so no compensating `|| true` here any more).
$(STDLIB_RT): force-stdlib-check $(STDLIB_REF) $(STDLIB_SRC) scripts/build-stdlib-rt.sh scripts/lib.sh \
              $(call tool_src,bir2cir) $(call tool_src,ilemit) $(call tool_src,dll2klib) \
              | build/bir2cir-bin/bir2cir.dll build/ilemit-bin/ilemit.dll build/dll2klib-bin/dll2klib.dll
	SCRIPT_NAME=make bash -c 'source scripts/lib.sh; need_stdlib_rt'
	@test -f "$@" || { echo "make: stdlib-rt did not produce $@ (see build/clr-stdlib-rt/*.err)"; exit 1; }

# ---- packaging -----------------------------------------------------------------------------------
# Apply the same produced-library configuration to prerequisite builds and the
# standalone pack. Compiler executable build configuration is independent.
pack: export DOTKT_BUILD_CONFIGURATION ?= Release
pack: toolchain ## the 5 NuGet packages (Sdk/Sdk.Mpp/Toolchain/Stdlib/Templates) -> build/nuget-feed
	bash scripts/pack-nuget.sh

# ==================================================================================================
# Verification gates (test suite entry points live beside their tests under tests/)
# ==================================================================================================
# Canonical verification consumes the same Release stdlib as packaging. Keep
# its prerequisite cache coherent across shards and recursive make invocations.
verify: export DOTKT_BUILD_CONFIGURATION ?= Release
verify-%: export DOTKT_BUILD_CONFIGURATION ?= Release
verify: ## run ALL gates (the canonical set + the packaged-SDK release gate)
	+$(MAKE) verify-core
	+$(MAKE) verify-packaged-sdk

# The canonical gate set EXCEPT the packaged-SDK gate. CI invokes the independently-runnable shard
# aggregates below. `verify-test-corpus` deliberately keeps schema/sanity after NUnit because those gates
# inspect the fresh BIR/CIR corpus emitted by that run. `make verify` remains the complete local set.
verify-core: ## every gate except the packaged-SDK release gate
	+$(MAKE) verify-tests
	+$(MAKE) verify-schema verify-sanity
	+$(MAKE) verify-lowering
	+$(MAKE) verify-integration

# Stable developer/gate.sh alias. The leaf gates themselves are owned by the CI shard targets below;
# keep this as composition only so adding behavior cannot create a second, CI-invisible gate definition.
verify-tests: ## canonical compiler behavior gate (categorized NUnit suites + ILVerify + the negative compile lane)
	+$(MAKE) verify-nunit
	+$(MAKE) verify-compile-fail

# Only CI requests a feed restored from the same workflow run. Never repack silently on stale/missing input.
VERIFY_FEED := $(if $(filter 1,$(DOTKT_VERIFY_PREBUILT_FEED)),verify-prebuilt-feed,pack)
VERIFY_TOOLS := $(if $(filter 1,$(DOTKT_VERIFY_PREBUILT_TOOLS)),verify-prebuilt-tools,toolchain stdlib)
verify-prebuilt-feed:
	@test -s $(FEED)/source-commit.txt && test "$$(<$(FEED)/source-commit.txt)" = "$$(git rev-parse HEAD)" || \
		{ echo "Expected a NuGet feed produced for the current checkout" >&2; exit 1; }

verify-prebuilt-tools:
	@test -s build/ci-tools-source-commit.txt && test "$$(<build/ci-tools-source-commit.txt)" = "$$(git rev-parse HEAD)" || \
		{ echo "Expected verify tools produced for the current checkout" >&2; exit 1; }
	@for path in $(KOTC) $(TOOL_DLLS) $(IR_TOOL_DLLS) $(FE_KLIB) $(STDLIB_REF) $(STDLIB_RT); do \
		test -s "$$path" || { echo "Missing Verify prerequisite: $$path" >&2; exit 1; }; done

verify-nunit: $(VERIFY_FEED) $(filter verify-prebuilt-tools,$(VERIFY_TOOLS)) ## categorized NUnit suites; emits the fresh corpus consumed by schema/sanity
ifneq ($(DOTKT_NUNIT_SHARD),roundtrip)
	python3 tests/ilverify/test_harness.py
	python3 tests/support/nunit/test_cohort.py
endif
	bash tests/run-nunit-tests.sh

verify-compile-fail: $(VERIFY_TOOLS) ## isolated negative-compilation diagnostic lane
	bash tests/compile-fail/run.sh

# CI shard: preserve the producer -> consumer ordering even if the outer make was invoked with -j.
verify-test-corpus: verify-nunit ## NUnit/ILVerify followed by schema + sanity over its freshly-emitted BIR/CIR
	$(MAKE) verify-schema verify-sanity

verify-integration: ## independent MSBuild/target/ABI/policy gates
	+$(MAKE) verify-integration-projects
	+$(MAKE) verify-target-universe
	+$(MAKE) verify-dll2klib

verify-integration-projects: $(VERIFY_TOOLS) ## project build/incremental, ABI, P/Invoke and policy checks
	+$(MAKE) verify-stdlib-upstream
	+$(MAKE) verify-stdlib-source-array
	+$(MAKE) verify-msbuild
	+$(MAKE) verify-csharp14-extension-abi
	+$(MAKE) verify-pinvoke
	+$(MAKE) verify-gate-selection

verify-dll2klib: $(VERIFY_TOOLS) ## native reference projections and execution
	+$(MAKE) dll2klib-e2e

verify-schema: ## BIR/CIR schema contract enforcer (types-are-nodes + canonical k over fresh BIR/CIR); run AFTER verify-nunit
	python3 tests/ir/test-corpus.py
	bash tests/ir/run-schema.sh
	python3 tests/ir/test-emitter-residual.py
	bash tests/ir/check-emitter-residual.sh

verify-sanity: ## offline IR-sanity gate (semantic invariants over fresh BIR/CIR); run AFTER verify-nunit
	python3 tests/ir/test-sanity-harness.py
	bash tests/ir/run-sanity.sh

verify-lowering: $(if $(filter 1,$(DOTKT_VERIFY_PREBUILT_TOOLS)),verify-prebuilt-tools,bir2cir stdlib-rt) ## synthetic BIR -> CIR assertions
	bash tests/ir/run-lowering.sh

verify-msbuild: $(VERIFY_TOOLS) ## stateful MSBuild integration
	bash tests/msbuild/run.sh

verify-gate-selection: ## change-aware gate selector policy self-test
	bash tests/gate-selection/run.sh

verify-packaged-sdk: ## packaged nupkg-resolution + cross-module async coroutine gate
	bash tests/packaged-sdk/run.sh

verify-packaged-sdk-shard: ## one CI shard against the prebuilt same-commit feed
	bash tests/packaged-sdk/run.sh --shard "$$DOTKT_PACKAGED_SDK_SHARD"

verify-target-universe: $(VERIFY_TOOLS) ## host-vs-target metadata scope calibration
	bash tests/target-universe/run.sh

verify-csharp14-extension-abi: ## released C# 14 static extension-member metadata oracle
	bash tests/special/csharp14-static-extensions/run.sh

verify-pinvoke: $(VERIFY_FEED) ## Kotlin DllImport -> MethodImport/runtime + dll2klib round-trip
	python3 tests/special/pinvoke/test-harness.py
	bash tests/special/pinvoke/run.sh

verify-stdlib-upstream: ## offline byte-for-byte check of the common, src and unsigned stdlib mirrors
	bash tests/stdlib-common-upstream/run.sh

verify-stdlib-source-array: $(VERIFY_TOOLS) ## source-owned stdlib array contracts and unchanged declaration metadata
	bash tests/stdlib-source-array/run.sh

# ==================================================================================================
# Dev conveniences
# ==================================================================================================
dev: ## compile (and run) one .kt: make dev SRC=Foo.kt [RUN=1 EXE=1 REF=x.dll NO_STDLIB=1 OUT=name DIR=dir]
	@test -n "$(SRC)" || { echo "usage: make dev SRC=path/to/Foo.kt [RUN=1 EXE=1 REF=x.dll NO_STDLIB=1 OUT=name DIR=dir]"; exit 2; }
	bash scripts/dotkt.sh $(if $(RUN),--run) $(if $(EXE),--exe) $(if $(REF),--ref "$(REF)") \
		$(if $(NO_STDLIB),--no-stdlib) \
		$(if $(OUT),-o "$(OUT)") $(if $(DIR),-d "$(DIR)") $(SRC)

dll2klib-e2e: ## CLR reference DLL -> standard metadata-only KLIB end-to-end regression
	bash tests/special/dll2klib-e2e/run.sh
	bash tests/special/native-function-pointers/run.sh
	bash tests/special/data-class-identity/run.sh
	bash tests/special/clr-class/run.sh
	bash tests/special/expression-quote/run.sh

dll2klib-index-benchmark: ## repeatable synthetic benchmark for dll2klib assembly indexes
	bash tests/special/dll2klib-local-index-benchmark/run.sh
	bash tests/special/dll2klib-external-delegate-index-benchmark/run.sh
	bash tests/special/dll2klib-batch-overhead-benchmark/run.sh

# ==================================================================================================
# Cleaning
# ==================================================================================================
clean: clean-tools clean-stdlib clean-pack ## everything below

clean-tools: ## the built tools (kotc install + build/<tool>-bin)
	rm -rf $(foreach t,$(TOOLS) backend,build/$(t)-bin) toolchain/ir/bin/Release toolchain/kotc/build/install

clean-stdlib: ## the built artifacts for both stdlib families (BIR + klib + ref + rt)
	rm -rf build/clr-stdlib build/clr-stdlib-rt build/clr-stdlib-frontend-klib \
	       build/clr-stdlib-shared build/stdlib-families/net8.0

clean-pack: ## the NuGet feed + the assembled package staging dirs
	rm -rf $(FEED) packaging/DotKt.Toolchain/tools packaging/DotKt.Stdlib/lib \
	       packaging/*/bin packaging/*/obj

# ==================================================================================================
help: ## this help
	@echo "kotlin/clr build interface (thin wrapper over scripts/ — see CLAUDE.md for the pipeline)"
	@echo
	@grep -hE '^[a-zA-Z0-9_-]+:.*## ' $(MAKEFILE_LIST) | \
		awk -F':.*## ' '{ printf "  \033[1m%-22s\033[0m %s\n", $$1, $$2 }'
	@printf "  \033[1m%-22s\033[0m %s\n" "ilemit|bir2cir|dll2klib" "build one .NET tool -> build/<tool>-bin"
	@echo
	@echo "Common flows:  make all   ·   make -j toolchain   ·   make stdlib   ·   make verify-tests"
	@echo "               make dev SRC=path/to/Foo.kt RUN=1"
