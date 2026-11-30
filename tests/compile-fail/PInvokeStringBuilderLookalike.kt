package System.Text

import System.Runtime.InteropServices.CharSet
import System.Runtime.InteropServices.DllImportAttribute
import System.Runtime.InteropServices.OutAttribute

class StringBuilder

@DllImportAttribute("missing", CharSet = CharSet.Unicode)
external fun lookalike(@OutAttribute buffer: StringBuilder): Int
