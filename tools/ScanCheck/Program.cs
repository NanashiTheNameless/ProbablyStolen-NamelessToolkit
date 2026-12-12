using System;
using System.Linq;
class P {
  static int Main(string[] a) {
    try {
      // In the game, ModLoader fills this from the assemblies loaded from the Managed folder.
      var fld = typeof(ModLoader).GetField("gameAssemblyNames", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
      var set = (System.Collections.Generic.HashSet<string>)fld.GetValue(null);
      foreach (var line in System.IO.File.ReadAllLines(a[2])) set.Add(System.IO.Path.GetFileNameWithoutExtension(line.Trim()));
      Console.WriteLine("Game assembly names loaded: " + set.Count);
      var r = ModScanner.Scan(new[]{ a[0] }, new[]{ System.IO.Path.GetFileNameWithoutExtension(a[0]) }.Concat(a.Length > 3 ? a[3].Split(',') : new string[0]).ToArray(), a[1], true);
      Console.WriteLine("Error: " + (r.Error ?? "(none)"));
      Console.WriteLine("Refused: " + r.Refused);
      Console.WriteLine("Methods scanned: " + r.MethodsScanned);
      Console.WriteLine("Capabilities: " + string.Join(", ", r.Capabilities));
      Console.WriteLine("Hard flags: " + r.HardFlags.Count);
      foreach (var f in r.HardFlags) Console.WriteLine("  HARD " + f);
      Console.WriteLine("Findings: " + r.Findings.Count);
      foreach (var f in r.Findings) Console.WriteLine("  " + f);
      Console.WriteLine("Pending: " + r.Pending.Count);
      foreach (var f in r.Pending) Console.WriteLine("  P " + f);
      return r.Refused ? 2 : 0;
    } catch (Exception e) { Console.WriteLine("HARNESS EXCEPTION: " + e); return 3; }
  }
}
