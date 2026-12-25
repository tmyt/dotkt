plugins {
	kotlin("jvm") version "2.5.0"
	application
}

repositories {
	mavenCentral()
}

dependencies {
	// The whole point: reuse the official frontend (Configuration / FIR / Fir2Ir).
	// We only own the backend (Kotlin IR -> C#) on top of this.
	implementation("org.jetbrains.kotlin:kotlin-compiler-embeddable:2.5.0")
	implementation("org.msgpack:msgpack-core:0.9.12")

	testImplementation(kotlin("test"))
}

kotlin {
	// Foojay auto-downloads a matching JDK (host has only a JRE). This also drives javac.
	jvmToolchain(21)
}

application {
	// CLI entry point of the Kotlin/CLR compiler (.kt -> BIR). The launcher binary, the module, and this dir are all
	// `kotc`; the internal Kotlin package is `kotc.*` too.
	mainClass.set("kotc.MainKt")
}

tasks.test {
	useJUnitPlatform()
}

// installDist resolves production artifacts only. Materialize both test
// classpaths for CI's offline consumers without executing any tests here.
tasks.register("resolveTestDependencies") {
	val compile = configurations.testCompileClasspath
	val runtime = configurations.testRuntimeClasspath
	doLast {
		compile.get().resolve()
		runtime.get().resolve()
	}
}
