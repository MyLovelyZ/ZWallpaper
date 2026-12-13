using System.Runtime.InteropServices;

// Load libmpv-2.dll only from the app's own folder (then System32 for its dependencies),
// never from the current directory or PATH, where someone could plant a look-alike DLL.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
