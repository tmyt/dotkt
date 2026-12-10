package System.Runtime.InteropServices

// A same-named attribute declared outside the platform is an ordinary attribute, not the DllImport pseudo-attribute.
annotation class DllImportAttribute(val dllName: String)

@DllImportAttribute("dotkt_pinvoke_probe")
external fun lookalikeImport(value: Int): Int
