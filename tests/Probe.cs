using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
class Probe
{
    [DllImport("kernel32.dll")] static extern bool IsDebuggerPresent();
    static void Main(string[] args) {
        File.WriteAllText(
            args[0],
            IsDebuggerPresent() || Debugger.IsAttached ? "debugger-attached" : "normal-no-debugger"
        );
    }
}
