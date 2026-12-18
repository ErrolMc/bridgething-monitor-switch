// DisplayHost.cs is the part of monitor-switch that talks to Windows. It uses the Windows
// display configuration API (QueryDisplayConfig / SetDisplayConfig), the same API behind
// Settings > Display > "Disconnect this display".
//
// What it does:
//   - lists the monitors Windows knows about: name, connection, whether Windows is using
//     it, whether it is the main display, its resolution and its position
//   - turns one monitor off in Windows (its windows move to the other screens)
//   - turns it back on, restoring the layout from before it was turned off
//   - applies Windows' own "Extend" layout, as Win+P > Extend does
//
// What it doesn't do: it opens no network connections, writes no files, changes nothing in
// the registry and starts no processes. It never uses SDC_SAVE_TO_DATABASE, so the layout
// Windows remembers for "Extend" stays the normal one. It exits when the extension closes
// its stdin.
//
// How it runs: extension/display.ts starts one long-lived
//   powershell.exe -NoProfile -NonInteractive -Command "...; Add-Type -Path '<this file>'; [MonitorSwitch.Host]::Run()"
// Add-Type compiles this file with the .NET Framework that ships with Windows. Run() then
// answers commands on stdin, one line each way:
//   in:  "<id> status" | "<id> off <name>" | "<id> on" | "<id> extend"
//   out: {"id":<id>,"type":"status","displays":[...]} | {"id":<id>,"type":"result","text":"..."}
//        | {"id":<id>,"type":"error","message":"..."}
// It prints {"id":0,"type":"ready"} once it's compiled.
//
// Add-Type in Windows PowerShell 5.1 compiles C# 5, so no string interpolation, ?. or out var.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

// DisplayCtl is the display code tested by hand on this PC. Keep its off/on logic as it is (see
// the README); the only addition is Target.Rotation, which Status() reads for display.
public static class DisplayCtl {
  [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint LowPart; public int HighPart; }
  [StructLayout(LayoutKind.Sequential)] public struct SRC { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }
  [StructLayout(LayoutKind.Sequential)] public struct RATIONAL { public uint Numerator; public uint Denominator; }
  [StructLayout(LayoutKind.Sequential)] public struct TGT { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation; public uint scaling; public RATIONAL refreshRate; public uint scanLineOrdering; public int targetAvailable; public uint statusFlags; }
  [StructLayout(LayoutKind.Sequential)] public struct PATH { public SRC sourceInfo; public TGT targetInfo; public uint flags; }
  [StructLayout(LayoutKind.Explicit, Size = 64)] public struct MODE {
    [FieldOffset(0)] public uint infoType; [FieldOffset(4)] public uint id; [FieldOffset(8)] public LUID adapterId;
    [FieldOffset(16)] public uint srcW; [FieldOffset(20)] public uint srcH; [FieldOffset(24)] public uint pixFmt;
    [FieldOffset(28)] public int srcX; [FieldOffset(32)] public int srcY;
    [FieldOffset(36)] public uint u36; [FieldOffset(40)] public uint u40; [FieldOffset(44)] public uint u44; [FieldOffset(48)] public uint u48;
    [FieldOffset(52)] public uint u52; [FieldOffset(56)] public uint u56; [FieldOffset(60)] public uint u60;
  }
  [StructLayout(LayoutKind.Sequential)] public struct HDR { public uint type; public uint size; public LUID adapterId; public uint id; }
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct TNAME {
    public HDR header; public uint flags; public uint outputTechnology; public ushort edidManufactureId; public ushort edidProductCodeId; public uint connectorInstance;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
  }

  [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint np, out uint nm);
  [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint np, [Out] PATH[] paths, ref uint nm, [Out] MODE[] modes, IntPtr topo);
  [DllImport("user32.dll")] static extern int SetDisplayConfig(uint np, [In] PATH[] paths, uint nm, [In] MODE[] modes, uint flags);
  [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref TNAME req);

  const uint QDC_ALL_PATHS = 1, QDC_ONLY_ACTIVE_PATHS = 2;
  const uint SDC_TOPOLOGY_EXTEND = 4, SDC_USE_SUPPLIED = 0x20, SDC_APPLY = 0x80, SDC_ALLOW_CHANGES = 0x400;
  const uint INVALID = 0xffffffff;

  public class Target { public string Name; public string Tech; public bool Available; public bool Active; public bool Primary; public int X; public int Y; public uint W; public uint H; public uint Rotation; }

  static void Query(uint flags, out PATH[] p, out MODE[] m) {
    uint np, nm; int r = GetDisplayConfigBufferSizes(flags, out np, out nm);
    if (r != 0) throw new Exception("GetDisplayConfigBufferSizes " + r);
    p = new PATH[np]; m = new MODE[nm];
    r = QueryDisplayConfig(flags, ref np, p, ref nm, m, IntPtr.Zero);
    if (r != 0) throw new Exception("QueryDisplayConfig " + r);
    Array.Resize(ref p, (int)np); Array.Resize(ref m, (int)nm);
  }

  static string Name(LUID a, uint id, out uint tech) {
    var t = new TNAME(); t.header.type = 2; t.header.size = (uint)Marshal.SizeOf(typeof(TNAME)); t.header.adapterId = a; t.header.id = id;
    tech = 0;
    if (DisplayConfigGetDeviceInfo(ref t) != 0) return "";
    tech = t.outputTechnology; return t.monitorFriendlyDeviceName ?? "";
  }

  static string TechName(uint t) {
    switch (t) { case 5: return "HDMI"; case 10: return "DisplayPort"; case 11: return "DisplayPort"; case 0: return "VGA"; case 4: return "DVI"; default: return "out" + t; }
  }

  public static List<Target> Status() {
    PATH[] p; MODE[] m; Query(QDC_ALL_PATHS, out p, out m);
    var d = new Dictionary<string, Target>();
    foreach (var path in p) {
      string key = path.targetInfo.adapterId.LowPart + ":" + path.targetInfo.adapterId.HighPart + ":" + path.targetInfo.id;
      Target t;
      if (!d.TryGetValue(key, out t)) {
        uint tech; string n = Name(path.targetInfo.adapterId, path.targetInfo.id, out tech);
        t = new Target { Name = n, Tech = TechName(tech) }; d[key] = t;
      }
      if (path.targetInfo.targetAvailable != 0) t.Available = true;
      if ((path.flags & 1) != 0) {
        t.Active = true; t.Rotation = path.targetInfo.rotation;
        uint i = path.sourceInfo.modeInfoIdx;
        if (i != INVALID && i < m.Length && m[i].infoType == 1) { t.X = m[i].srcX; t.Y = m[i].srcY; t.W = m[i].srcW; t.H = m[i].srcH; t.Primary = t.X == 0 && t.Y == 0; }
      }
    }
    return d.Values.Where(t => t.Name != "" && (t.Available || t.Active)).OrderBy(t => t.Name).ToList();
  }

  static PATH[] snapP; static MODE[] snapM;
  public static bool HasSnapshot { get { return snapP != null; } }

  public static string Disable(string match) {
    PATH[] p; MODE[] m; Query(QDC_ONLY_ACTIVE_PATHS, out p, out m);
    var keep = new List<PATH>(); bool found = false;
    foreach (var path in p) {
      uint tech; string n = Name(path.targetInfo.adapterId, path.targetInfo.id, out tech);
      if (n.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0) found = true; else keep.Add(path);
    }
    if (!found) return "nothing to do: no active display matching " + match;
    if (keep.Count == 0) return "refused: it is the only active display";
    var newModes = new List<MODE>(); var map = new Dictionary<uint, uint>();
    Func<uint, uint> remap = idx => {
      if (idx == INVALID || idx >= m.Length) return idx;
      uint ni; if (!map.TryGetValue(idx, out ni)) { ni = (uint)newModes.Count; newModes.Add(m[idx]); map[idx] = ni; }
      return ni;
    };
    var kp = keep.ToArray();
    for (int i = 0; i < kp.Length; i++) { kp[i].sourceInfo.modeInfoIdx = remap(kp[i].sourceInfo.modeInfoIdx); kp[i].targetInfo.modeInfoIdx = remap(kp[i].targetInfo.modeInfoIdx); }
    var nm = newModes.ToArray();
    if (!nm.Any(x => x.infoType == 1 && x.srcX == 0 && x.srcY == 0)) {
      var first = nm.First(x => x.infoType == 1); int dx = -first.srcX, dy = -first.srcY;
      for (int i = 0; i < nm.Length; i++) if (nm[i].infoType == 1) { nm[i].srcX += dx; nm[i].srcY += dy; }
    }
    int r = SetDisplayConfig((uint)kp.Length, kp, (uint)nm.Length, nm, SDC_APPLY | SDC_USE_SUPPLIED | SDC_ALLOW_CHANGES);
    if (r != 0) return "FAILED: SetDisplayConfig returned " + r;
    snapP = p; snapM = m;
    return "turned off " + match;
  }

  public static string Enable() {
    if (snapP != null) {
      int r = SetDisplayConfig((uint)snapP.Length, snapP, (uint)snapM.Length, snapM, SDC_APPLY | SDC_USE_SUPPLIED | SDC_ALLOW_CHANGES);
      if (r == 0) { snapP = null; snapM = null; return "turned back on (restored previous layout)"; }
      return "previous layout failed (" + r + "); " + Extend();
    }
    return Extend();
  }

  public static string Extend() {
    int r = SetDisplayConfig(0, null, 0, null, SDC_APPLY | SDC_TOPOLOGY_EXTEND);
    return r == 0 ? "applied Windows 'Extend' layout" : "FAILED: Extend returned " + r;
  }
}

namespace MonitorSwitch
{
    // the read loop display.ts talks to
    public static class Host
    {
        public static void Run()
        {
            var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
            output.WriteLine("{\"id\":0,\"type\":\"ready\"}");
            output.Flush();

            string line;
            while ((line = Console.In.ReadLine()) != null)
            {
                line = line.Trim();
                int space = line.IndexOf(' ');
                int id;
                if (space < 0 || !int.TryParse(line.Substring(0, space), out id)) continue;
                string body;
                try { body = Handle(line.Substring(space + 1).Trim()); }
                catch (Exception e) { body = "\"type\":\"error\",\"message\":" + Json(e.Message); }
                output.WriteLine("{\"id\":" + id + "," + body + "}");
                output.Flush();
            }
        }

        // one command: status, off <name>, on or extend
        static string Handle(string command)
        {
            if (command == "status") return Status();
            if (command == "on") return Result(DisplayCtl.Enable());
            if (command == "extend") return Result(DisplayCtl.Extend());
            if (command.StartsWith("off "))
            {
                string match = command.Substring(4).Trim();
                if (match.Length == 0) throw new ArgumentException("off needs a monitor name");
                return Result(DisplayCtl.Disable(match));
            }
            throw new ArgumentException("unknown command: " + command);
        }

        static string Result(string text)
        {
            return "\"type\":\"result\",\"text\":" + Json(text) + ",\"snapshot\":" + (DisplayCtl.HasSnapshot ? "true" : "false");
        }

        static string Status()
        {
            var json = new StringBuilder("\"type\":\"status\",\"snapshot\":");
            json.Append(DisplayCtl.HasSnapshot ? "true" : "false").Append(",\"displays\":[");
            bool first = true;
            foreach (var t in DisplayCtl.Status())
            {
                if (!first) json.Append(',');
                first = false;
                json.Append("{\"name\":").Append(Json(t.Name))
                    .Append(",\"connection\":").Append(Json(t.Tech))
                    .Append(",\"connected\":").Append(t.Available ? "true" : "false")
                    .Append(",\"on\":").Append(t.Active ? "true" : "false")
                    .Append(",\"main\":").Append(t.Primary ? "true" : "false")
                    // the source mode is the size before rotation, so a portrait monitor (90 or 270) swaps
                    .Append(",\"width\":").Append(Portrait(t) ? t.H : t.W)
                    .Append(",\"height\":").Append(Portrait(t) ? t.W : t.H)
                    .Append(",\"rotation\":").Append(Degrees(t.Rotation))
                    .Append(",\"x\":").Append(t.X)
                    .Append(",\"y\":").Append(t.Y)
                    .Append('}');
            }
            return json.Append(']').ToString();
        }

        static bool Portrait(DisplayCtl.Target t) { return t.Rotation == 2 || t.Rotation == 4; }

        // DISPLAYCONFIG_ROTATION: 1 identity, 2 rotate 90, 3 rotate 180, 4 rotate 270
        static int Degrees(uint rotation) { return rotation >= 1 && rotation <= 4 ? (int)(rotation - 1) * 90 : 0; }

        // escapes everything outside printable ascii, so the console encoding never matters
        static string Json(string value)
        {
            if (value == null) return "null";
            var json = new StringBuilder("\"");
            foreach (char c in value)
            {
                if (c == '"') json.Append("\\\"");
                else if (c == '\\') json.Append("\\\\");
                else if (c < 0x20 || c > 0x7e) json.Append("\\u").Append(((int)c).ToString("x4"));
                else json.Append(c);
            }
            return json.Append('"').ToString();
        }
    }
}
