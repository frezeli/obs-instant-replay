// OBS Instant Replay: turns OBS Studio into an NVIDIA/AMD-style instant replay recorder.
// One program does everything:
//   obs-instant-replay.exe                     settings window (first run: sets everything up)
//   obs-instant-replay.exe <clip.mp4> ...      "Export for admins": copy of the clip with only the No Discord track
//   obs-instant-replay.exe --popup <kind> ...  on-screen popup + sound (called by the OBS script)
//   obs-instant-replay.exe --status            status icons in the corner while OBS runs (started by the OBS script)
//   obs-instant-replay.exe --apply             apply saved settings without the window (log in %LOCALAPPDATA%\obs-instant-replay\log.txt)
//   obs-instant-replay.exe --screenshot <png>  render the settings window to an image
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("OBS Instant Replay")]
[assembly: AssemblyProduct("OBS Instant Replay")]
[assembly: AssemblyVersion("0.1.2.0")]
[assembly: AssemblyFileVersion("0.1.2.0")]
[assembly: AssemblyInformationalVersion("0.1.2")]

static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main(string[] args)
    {
        SetProcessDPIAware();
        if (args.Length >= 2 && args[0] == "--popup") return Popup.Run(args);
        if (args.Length >= 1 && args[0] == "--status") return StatusOverlay.Run(args);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            if (args.Length >= 1 && args[0] == "--apply")
                return Installer.Apply(Settings.Load(), false, Util.Log) ? 0 : 1;
            if (args.Length >= 1 && args[0] == "--check-obs-download")
            {
                // looks up the OBS installer without downloading it (for testing)
                Installer.ObsRelease r = Installer.LatestObsRelease();
                Util.Log("latest OBS: " + r.Version + " " + r.Name + " " + r.Size + " bytes, sha256 " + (r.Sha256 ?? "(none)") + ", " + r.Url);
                return 0;
            }
            if (args.Length >= 1 && args[0] == "--check-ffmpeg-download")
            {
                // looks up FFmpeg without downloading it (for testing)
                AdminExport.Download d = AdminExport.FindFfmpeg();
                Util.Log("FFmpeg: " + d.Name + " " + d.Size + " bytes, sha256 " + (d.Sha256 ?? "(none)") + ", " + d.Url);
                return 0;
            }
            if (args.Length >= 2 && args[0] == "--screenshot")
            {
                SettingsForm.Screenshot(args[1]);
                return 0;
            }
            AdminExport.Unattended = args.Contains("--yes"); // testing: no questions, no Explorer window
            string[] files = args.Where(File.Exists).ToArray();
            if (files.Length > 0) return AdminExport.Run(files);
            Application.Run(new SettingsForm());
            return 0;
        }
        catch (Exception ex)
        {
            Util.Log(ex.ToString());
            MessageBox.Show(ex.Message, "OBS Instant Replay", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}

static class Paths
{
    public static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "obs-instant-replay");
    public static readonly string Exe = Path.Combine(InstallDir, "obs-instant-replay.exe");
    public static readonly string SettingsFile = Path.Combine(InstallDir, "settings.json");
    public static readonly string Lua = Path.Combine(InstallDir, "obs-instant-replay.lua");
    public static readonly string Ffmpeg = Path.Combine(InstallDir, "ffmpeg", "ffmpeg.exe");
    public static readonly string LogFile = Path.Combine(InstallDir, "log.txt");
    public static readonly string Backup = Path.Combine(InstallDir, "obs-backup");
    public static readonly string ObsConfig = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obs-studio");
    public const string ProfileName = "Instant Replay";
    public const string ProfileDir = "Instant_Replay";
    public const string CollectionName = "Instant Replay";
    public const string CollectionFile = "Instant_Replay";
}

static class Util
{
    public static readonly Encoding Utf8 = new UTF8Encoding(false);

    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Paths.InstallDir);
            File.AppendAllText(Paths.LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
    }

    public static string ReadShared(string path)
    {
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(fs))
            return reader.ReadToEnd();
    }

    public static Dictionary<string, object> Obj(params object[] kv)
    {
        var d = new Dictionary<string, object>();
        for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
        return d;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    public static double RamGb()
    {
        var m = new MemoryStatus();
        m.Length = (uint)Marshal.SizeOf(m);
        return GlobalMemoryStatusEx(ref m) ? m.TotalPhys / 1073741824.0 : 16;
    }

    // WScript.Shell through reflection, so no extra references are needed
    public static void MakeShortcut(string lnk, string target, string arguments, string workDir, string description)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(shellType);
        object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
        Type t = sc.GetType();
        t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
        t.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { arguments ?? "" });
        t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workDir ?? Path.GetDirectoryName(target) });
        t.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { description ?? "" });
        t.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
    }

    public static string ShortcutTarget(string lnk)
    {
        try
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            return (string)sc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null);
        }
        catch { return ""; }
    }
}

public class Settings
{
    public int ReplayMinutes { get; set; }
    public string Quality { get; set; }
    public string Resolution { get; set; }
    public int Fps { get; set; }
    public string Codec { get; set; }
    public string SaveFolder { get; set; }
    public bool Popups { get; set; }
    public bool Sounds { get; set; }
    public bool StatusIcons { get; set; }
    public bool StartWithWindows { get; set; }
    public bool ReplayOnStart { get; set; }
    public Dictionary<string, string> Hotkeys { get; set; }
    public List<string> KnownEncoders { get; set; }

    public Settings()
    {
        ReplayMinutes = 5;
        Quality = "High";
        Resolution = "1080p";
        Fps = 60;
        Codec = "H.264";
        SaveFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        Popups = true;
        Sounds = true;
        StatusIcons = true;
        StartWithWindows = true;
        ReplayOnStart = false;
        Hotkeys = DefaultHotkeys();
        KnownEncoders = new List<string>();
    }

    public static Dictionary<string, string> DefaultHotkeys()
    {
        var d = new Dictionary<string, string>();
        d["ToggleReplay"] = "Alt+Shift+F10";
        d["SaveReplay"] = "Alt+F10";
        d["ToggleRecording"] = "Alt+F9";
        d["GameScene"] = "Alt+F7";
        d["DesktopScene"] = "Alt+F8";
        d["ToggleMic"] = "Ctrl+Shift+M";
        return d;
    }

    public static bool Exists() { return File.Exists(Paths.SettingsFile); }

    public static Settings Load()
    {
        try
        {
            if (Exists())
            {
                var s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(Paths.SettingsFile));
                if (s.Hotkeys == null) s.Hotkeys = DefaultHotkeys();
                foreach (var kv in DefaultHotkeys()) if (!s.Hotkeys.ContainsKey(kv.Key)) s.Hotkeys[kv.Key] = kv.Value;
                if (s.KnownEncoders == null) s.KnownEncoders = new List<string>();
                if (string.IsNullOrEmpty(s.SaveFolder)) s.SaveFolder = new Settings().SaveFolder;
                return s;
            }
        }
        catch (Exception ex) { Util.Log("settings unreadable, using defaults: " + ex.Message); }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Paths.InstallDir);
        File.WriteAllText(Paths.SettingsFile, new JavaScriptSerializer().Serialize(this), Util.Utf8);
    }
}

// Windows virtual keys <-> the names OBS stores in its config
static class HotkeyMap
{
    public class Key { public string Token; public int Vk; public string Obs; }
    public class Combo { public bool Ctrl, Alt, Shift; public Key Key; }

    static readonly List<Key> Table = Build();

    static List<Key> Build()
    {
        var t = new List<Key>();
        for (int i = 1; i <= 24; i++) t.Add(new Key { Token = "F" + i, Vk = 0x6F + i, Obs = "OBS_KEY_F" + i });
        for (char c = 'A'; c <= 'Z'; c++) t.Add(new Key { Token = c.ToString(), Vk = c, Obs = "OBS_KEY_" + c });
        for (int i = 0; i <= 9; i++)
        {
            t.Add(new Key { Token = i.ToString(), Vk = 0x30 + i, Obs = "OBS_KEY_" + i });
            t.Add(new Key { Token = "Num" + i, Vk = 0x60 + i, Obs = "OBS_KEY_NUM" + i });
        }
        t.Add(new Key { Token = "Home", Vk = 0x24, Obs = "OBS_KEY_HOME" });
        t.Add(new Key { Token = "End", Vk = 0x23, Obs = "OBS_KEY_END" });
        t.Add(new Key { Token = "Insert", Vk = 0x2D, Obs = "OBS_KEY_INSERT" });
        t.Add(new Key { Token = "Delete", Vk = 0x2E, Obs = "OBS_KEY_DELETE" });
        t.Add(new Key { Token = "PageUp", Vk = 0x21, Obs = "OBS_KEY_PAGEUP" });
        t.Add(new Key { Token = "PageDown", Vk = 0x22, Obs = "OBS_KEY_PAGEDOWN" });
        t.Add(new Key { Token = "Pause", Vk = 0x13, Obs = "OBS_KEY_PAUSE" });
        t.Add(new Key { Token = "ScrollLock", Vk = 0x91, Obs = "OBS_KEY_SCROLLLOCK" });
        t.Add(new Key { Token = "PrintScreen", Vk = 0x2C, Obs = "OBS_KEY_PRINT" });
        t.Add(new Key { Token = "-", Vk = 0xBD, Obs = "OBS_KEY_MINUS" });
        t.Add(new Key { Token = "=", Vk = 0xBB, Obs = "OBS_KEY_PLUS" }); // OBS names the =/+ key PLUS
        return t;
    }

    public static Key FromVk(int vk) { return Table.FirstOrDefault(k => k.Vk == vk); }

    public static Combo Parse(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var c = new Combo();
        string rest = text;
        while (true)
        {
            if (rest.StartsWith("Ctrl+")) { c.Ctrl = true; rest = rest.Substring(5); }
            else if (rest.StartsWith("Alt+")) { c.Alt = true; rest = rest.Substring(4); }
            else if (rest.StartsWith("Shift+")) { c.Shift = true; rest = rest.Substring(6); }
            else break;
        }
        c.Key = Table.FirstOrDefault(k => k.Token == rest);
        return c.Key == null ? null : c;
    }

    public static string Format(bool ctrl, bool alt, bool shift, Key key)
    {
        return (ctrl ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (shift ? "Shift+" : "") + key.Token;
    }

    public static List<object> BindingList(string text)
    {
        var list = new List<object>();
        Combo c = Parse(text);
        if (c == null) return list;
        var b = new Dictionary<string, object>();
        if (c.Ctrl) b["control"] = true;
        if (c.Alt) b["alt"] = true;
        if (c.Shift) b["shift"] = true;
        b["key"] = c.Key.Obs;
        list.Add(b);
        return list;
    }

    public static string BindingJson(string text)
    {
        return new JavaScriptSerializer().Serialize(Util.Obj("bindings", BindingList(text)));
    }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    // true if another program has already claimed this key combination system-wide
    public static bool TakenByOtherProgram(string text)
    {
        Combo c = Parse(text);
        if (c == null) return false;
        uint mods = (c.Alt ? 1u : 0) | (c.Ctrl ? 2u : 0) | (c.Shift ? 4u : 0) | 0x4000u;
        if (!RegisterHotKey(IntPtr.Zero, 0x5150, mods, (uint)c.Key.Vk)) return true;
        UnregisterHotKey(IntPtr.Zero, 0x5150);
        return false;
    }
}

static class Encoders
{
    // preferred order: NVIDIA, AMD, Intel hardware encoders, then the CPU
    static readonly string[] H264 = { "obs_nvenc_h264_tex", "jim_nvenc", "h264_texture_amf", "obs_qsv11_v2", "obs_qsv11" };
    static readonly string[] AV1 = { "obs_nvenc_av1_tex", "jim_av1_nvenc", "av1_texture_amf", "obs_qsv11_av1" };
    static string vendor;

    public static string Vendor()
    {
        if (vendor != null) return vendor;
        vendor = "";
        try
        {
            var names = new List<string>();
            using (var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                foreach (ManagementObject o in searcher.Get()) names.Add(Convert.ToString(o["Name"]));
            string all = string.Join(" | ", names);
            if (all.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0) vendor = "NVIDIA";
            else if (all.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0 || all.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase) >= 0) vendor = "AMD";
            else if (all.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0) vendor = "Intel";
        }
        catch { }
        return vendor;
    }

    public static string Pick(string codec, List<string> known, Version obsVersion)
    {
        if (known != null && known.Count > 0)
        {
            if (codec == "AV1") foreach (string id in AV1) if (known.Contains(id)) return id;
            foreach (string id in H264) if (known.Contains(id)) return id;
            return "obs_x264";
        }
        // OBS hasn't run yet: guess from the graphics card; Installer checks OBS's own list afterwards
        string v = Vendor();
        if (v == "NVIDIA") return obsVersion.Major >= 31 ? "obs_nvenc_h264_tex" : "jim_nvenc";
        if (v == "AMD") return "h264_texture_amf";
        if (v == "Intel") return "obs_qsv11_v2";
        return "obs_x264";
    }

    public static bool HasAv1(List<string> known) { return known.Any(k => AV1.Contains(k)); }

    public static string Describe(string id)
    {
        string who = id.Contains("nvenc") ? "NVIDIA graphics card" : id.Contains("amf") ? "AMD graphics card"
            : id.Contains("qsv") ? "Intel graphics" : "CPU (no hardware encoder found; uses more CPU)";
        return who + ", " + (id.Contains("av1") ? "AV1" : "H.264");
    }

    public static string SettingsJson(string id, int kbps)
    {
        var s = Util.Obj("rate_control", "CBR", "bitrate", kbps, "keyint_sec", 2);
        if (id.Contains("nvenc")) { s["preset2"] = "p5"; s["tune"] = "hq"; s["multipass"] = "qres"; }
        else if (id.Contains("amf")) { s["preset"] = "quality"; }
        else if (id.Contains("qsv")) { s["target_usage"] = "TU4"; }
        else { s["preset"] = "veryfast"; }
        return new JavaScriptSerializer().Serialize(s);
    }

    public static List<string> FromLog(string logText)
    {
        var list = new List<string>();
        int start = logText.IndexOf("Video Encoders:", StringComparison.Ordinal);
        if (start < 0) return list;
        int end = logText.IndexOf("Audio Encoders:", start, StringComparison.Ordinal);
        if (end < 0) end = logText.Length;
        foreach (Match m in Regex.Matches(logText.Substring(start, end - start), @"\t- (\S+) \("))
            list.Add(m.Groups[1].Value);
        return list;
    }

    public static List<string> FromLatestLog()
    {
        string log = Obs.LatestLog();
        return log == null ? new List<string>() : FromLog(Util.ReadShared(log));
    }
}

static class Calc
{
    public static Size OutputSize(string resolution, Size baseSize)
    {
        int h = resolution == "720p" ? 720 : resolution == "1080p" ? 1080 : resolution == "1440p" ? 1440 : baseSize.Height;
        if (h > baseSize.Height) h = baseSize.Height;
        int w = (int)Math.Round(baseSize.Width * (double)h / baseSize.Height / 2) * 2;
        return new Size(w, h);
    }

    public static int Kbps(Settings s, Size output, string encoder)
    {
        double k = s.Quality == "Low" ? 12000 : s.Quality == "Medium" ? 20000 : s.Quality == "Very high" ? 45000 : 30000;
        k *= Math.Pow(output.Width * output.Height / (1920.0 * 1080), 0.75) * Math.Pow(s.Fps / 60.0, 0.6);
        if (encoder.Contains("av1")) k *= 0.7;
        if (encoder == "obs_x264") k = Math.Min(k, 20000);
        return (int)(Math.Round(k / 500) * 500);
    }

    // megabytes of a clip of this length: video plus six 160 kbps audio tracks
    public static int ClipMb(int kbps, int seconds) { return (int)((kbps + 6 * 160) * (double)seconds / 8 / 1024); }
}

static class DisplayInfo
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string device, int index, ref DisplayDevice dd, int flags);

    public static Size PrimarySize() { return Screen.PrimaryScreen.Bounds.Size; }

    public static string PrimaryId()
    {
        var dd = new DisplayDevice();
        dd.Size = Marshal.SizeOf(dd);
        return EnumDisplayDevices(Screen.PrimaryScreen.DeviceName, 0, ref dd, 1) ? dd.Id : "";
    }
}

static class Ini
{
    public static void Set(string path, string section, string key, string value, bool onlyIfMissing)
    {
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
        if (lines.Count > 0) lines[0] = lines[0].TrimStart('\uFEFF');
        int start = lines.FindIndex(l => l.Trim() == "[" + section + "]");
        if (start < 0)
        {
            if (lines.Count > 0 && lines[lines.Count - 1].Trim() != "") lines.Add("");
            lines.Add("[" + section + "]");
            lines.Add(key + "=" + value);
        }
        else
        {
            int i = start + 1;
            bool found = false;
            for (; i < lines.Count && !lines[i].StartsWith("["); i++)
            {
                if (lines[i].StartsWith(key + "="))
                {
                    if (!onlyIfMissing) lines[i] = key + "=" + value;
                    found = true;
                    break;
                }
            }
            if (!found) lines.Insert(start + 1, key + "=" + value);
        }
        File.WriteAllLines(path, lines, Util.Utf8);
    }

    public static string Escape(string path) { return path.Replace("\\", "\\\\"); }
}

static class Obs
{
    public static string FindExe()
    {
        var candidates = new List<string>();
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view).OpenSubKey(@"SOFTWARE\OBS Studio"))
                {
                    string dir = key == null ? null : key.GetValue("") as string;
                    if (!string.IsNullOrEmpty(dir)) candidates.Add(Path.Combine(dir, @"bin\64bit\obs64.exe"));
                }
            }
            catch { }
        }
        candidates.Add(@"C:\Program Files\obs-studio\bin\64bit\obs64.exe");
        return candidates.FirstOrDefault(File.Exists);
    }

    public static Version GetVersion(string exe)
    {
        var v = FileVersionInfo.GetVersionInfo(exe);
        Match m = Regex.Match(v.ProductVersion ?? "", @"^(\d+)\.(\d+)(?:\.(\d+))?");
        if (m.Success) return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
        return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
    }

    public static Process Running()
    {
        Process[] p = Process.GetProcessesByName("obs64");
        return p.Length > 0 ? p[0] : null;
    }

    public static string LatestLog()
    {
        string dir = Path.Combine(Paths.ObsConfig, "logs");
        if (!Directory.Exists(dir)) return null;
        return new DirectoryInfo(dir).GetFiles("*.txt").OrderBy(f => f.LastWriteTimeUtc).Select(f => f.FullName).LastOrDefault();
    }

    // which outputs the running OBS has active, read from its log
    public static List<string> ActiveOutputs()
    {
        var active = new List<string>();
        string log = Running() == null ? null : LatestLog();
        if (log == null) return active;
        string text = Util.ReadShared(log);
        foreach (string output in new[] { "Replay Buffer", "Recording", "Streaming" })
        {
            MatchCollection m = Regex.Matches(text, "==== " + output + " (Start|Stop)");
            if (m.Count > 0 && m[m.Count - 1].Groups[1].Value == "Start")
                active.Add(output == "Replay Buffer" ? "Instant Replay" : output.ToLower());
        }
        return active;
    }

    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    static void PostClose(int pid)
    {
        EnumWindows((hwnd, l) =>
        {
            uint owner;
            GetWindowThreadProcessId(hwnd, out owner);
            if (owner == pid)
            {
                var title = new StringBuilder(256);
                GetWindowText(hwnd, title, 256);
                if (title.ToString().StartsWith("OBS ")) PostMessage(hwnd, 0x10, IntPtr.Zero, IntPtr.Zero);
            }
            return true;
        }, IntPtr.Zero);
    }

    // closes OBS the normal way, so it saves its settings
    public static bool Close(bool interactive)
    {
        Process p = Running();
        if (p == null) return true;
        PostClose(p.Id);
        if (p.WaitForExit(20000)) return true;
        while (interactive)
        {
            if (Installer.Ask("OBS didn't close by itself. Right-click its icon in the tray and choose Exit, then press Yes.\n\nPress No to cancel.") == false) return false;
            if (p.WaitForExit(5000)) return true;
        }
        return false;
    }

    public static string LaunchArgs(Settings s)
    {
        string args = "--minimize-to-tray --disable-shutdown-check --profile \"" + Paths.ProfileName + "\" --collection \"" + Paths.CollectionName + "\"";
        if (s.ReplayOnStart) args += " --startreplaybuffer";
        return args;
    }

    public static void Launch(string exe, Settings s)
    {
        var psi = new ProcessStartInfo(exe, LaunchArgs(s));
        psi.WorkingDirectory = Path.GetDirectoryName(exe); // OBS needs its own folder as the working directory
        psi.UseShellExecute = false;
        Process.Start(psi);
    }

    public static List<string> WaitForEncoderList(DateTime launched, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            Thread.Sleep(500);
            string log = LatestLog();
            // only the log this launch created, not the one the previous OBS left behind
            if (log != null && File.GetCreationTime(log) >= launched.AddSeconds(-2))
            {
                List<string> list = Encoders.FromLog(Util.ReadShared(log));
                if (list.Count > 0) return list;
            }
        }
        return new List<string>();
    }
}

static class Collection
{
    static Dictionary<string, object> Source(string name, string id, Dictionary<string, object> settings, int mixers)
    {
        return Util.Obj("name", name, "uuid", Guid.NewGuid().ToString(), "id", id, "versioned_id", id, "settings", settings,
            "mixers", mixers, "sync", 0, "flags", 0, "volume", 1.0, "balance", 0.5, "enabled", true, "muted", false,
            "monitoring_type", 0, "hotkeys", Util.Obj(), "private_settings", Util.Obj());
    }

    static Dictionary<string, object> Item(Dictionary<string, object> source, int id, Size canvas, bool video)
    {
        return Util.Obj("name", source["name"], "source_uuid", source["uuid"], "visible", true, "locked", false, "rot", 0.0,
            "pos", Util.Obj("x", 0.0, "y", 0.0), "scale", Util.Obj("x", 1.0, "y", 1.0), "align", 5,
            "bounds_type", video ? 2 : 0, "bounds_align", 0, "bounds_crop", false,
            "bounds", Util.Obj("x", (double)canvas.Width, "y", (double)canvas.Height),
            "crop_left", 0, "crop_top", 0, "crop_right", 0, "crop_bottom", 0, "id", id, "group_item_backup", false,
            "scale_filter", "disable", "blend_method", "default", "blend_type", "normal",
            "show_transition", Util.Obj("duration", 0), "hide_transition", Util.Obj("duration", 0), "private_settings", Util.Obj());
    }

    static Dictionary<string, object> GameCapture(string name, string window, int priority)
    {
        return Source(name, "game_capture", Util.Obj("capture_mode", window == null ? "any_fullscreen" : "window", "window", window ?? "",
            "priority", priority, "anti_cheat_hook", true, "capture_cursor", true, "capture_audio", false), 0);
    }

    static Dictionary<string, object> AppAudio(string name, string window, int priority, int mixers)
    {
        return Source(name, "wasapi_process_output_capture", Util.Obj("window", window, "priority", priority), mixers);
    }

    static Dictionary<string, object> Scene(string name, Dictionary<string, object>[] video, Dictionary<string, object>[] audio, Size canvas, string hotkey)
    {
        var items = new List<object>();
        int id = 0;
        foreach (var v in video) items.Add(Item(v, ++id, canvas, true));
        foreach (var a in audio) items.Add(Item(a, ++id, canvas, false));
        var scene = Source(name, "scene", Util.Obj("custom_size", false, "id_counter", id, "items", items), 0);
        scene["hotkeys"] = Util.Obj("OBSBasic.SelectScene", HotkeyMap.BindingList(hotkey));
        return scene;
    }

    // Tracks: 1 everything, 2 game + mic, 3 Discord, 4 game, 5 mic, 6 Spotify (bit n-1 of "mixers" = track n)
    public static string Build(Settings s, Size canvas)
    {
        const string GtaWindow = "FiveM:grcWindow:FiveM_GTAProcess.exe";            // priority 0 = any GTA window, any game build
        const string ValorantWindow = "VALORANT  :UnrealWindow:VALORANT-Win64-Shipping.exe"; // priority 2 = by exe
        var screen = Source("Screen", "monitor_capture", Util.Obj("monitor_id", DisplayInfo.PrimaryId(), "capture_cursor", true), 0);
        var anyGame = GameCapture("Game Capture", null, 0);
        var valorant = GameCapture("VALORANT capture", ValorantWindow, 2);
        var gta = GameCapture("FiveM / GTA capture", GtaWindow, 0);
        var audio = new[]
        {
            AppAudio("Game audio (FiveM / GTA)", GtaWindow, 0, 2 | 8),
            AppAudio("Game audio (VALORANT)", ValorantWindow, 2, 2 | 8),
            AppAudio("Discord audio", "Discord:Chrome_WidgetWin_1:Discord.exe", 2, 4),
            AppAudio("Spotify", "Spotify:Chrome_WidgetWin_0:Spotify.exe", 2, 32),
        };
        // items are listed bottom first: the screen shows only when no game capture has a picture
        var game = Scene("Game", new[] { screen, anyGame, valorant, gta }, audio, canvas, s.Hotkeys["GameScene"]);
        var desktop = Scene("Desktop", new[] { screen }, audio, canvas, s.Hotkeys["DesktopScene"]);
        var sources = new List<object> { screen, anyGame, valorant, gta };
        sources.AddRange(audio);
        sources.Add(game);
        sources.Add(desktop);
        var root = Util.Obj(
            "name", Paths.CollectionName,
            "current_scene", "Game", "current_program_scene", "Game",
            "scene_order", new List<object> { Util.Obj("name", "Game"), Util.Obj("name", "Desktop") },
            "sources", sources, "groups", new List<object>(),
            "DesktopAudioDevice1", Source("Desktop Audio", "wasapi_output_capture", Util.Obj("device_id", "default"), 1),
            "AuxAudioDevice1", Source("Mic/Aux", "wasapi_input_capture", Util.Obj("device_id", "default"), 1 | 2 | 16),
            "current_transition", "Fade", "transition_duration", 300, "transitions", new List<object>(),
            "modules", Util.Obj("scripts-tool", new List<object> { Util.Obj("path", Paths.Lua.Replace('\\', '/'), "settings", Util.Obj("mic_mute_hotkey", HotkeyMap.BindingList(s.Hotkeys["ToggleMic"]))) }),
            "preview_locked", false, "version", 2);
        var json = new JavaScriptSerializer();
        json.MaxJsonLength = int.MaxValue;
        return json.Serialize(root);
    }
}

static class Installer
{
    static Form owner;
    public static void SetOwner(Form f) { owner = f; }

    // Yes/No question; without a window (--apply) everything is answered yes
    public static bool Ask(string question)
    {
        if (owner == null) return true;
        Func<bool> show = () => MessageBox.Show(owner, question, "OBS Instant Replay", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        return owner.InvokeRequired ? (bool)owner.Invoke(show) : show();
    }

    public class ObsRelease { public string Version, Name, Url, Sha256; public long Size; }

    // the newest official Windows installer, from OBS's own GitHub releases
    public static ObsRelease LatestObsRelease()
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        string json;
        using (var wc = new WebClient())
        {
            wc.Headers[HttpRequestHeader.UserAgent] = "obs-instant-replay";
            wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
            json = wc.DownloadString("https://api.github.com/repos/obsproject/obs-studio/releases/latest");
        }
        var release = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        foreach (object item in (System.Collections.ArrayList)release["assets"])
        {
            var asset = (Dictionary<string, object>)item;
            string name = (string)asset["name"];
            if (!Regex.IsMatch(name, @"Windows.*x64.*Installer\.exe$|Full-Installer-x64\.exe$", RegexOptions.IgnoreCase)) continue;
            object digest;
            asset.TryGetValue("digest", out digest);
            string sha = digest as string;
            return new ObsRelease
            {
                Version = (string)release["tag_name"], Name = name, Url = (string)asset["browser_download_url"],
                Size = Convert.ToInt64(asset["size"]),
                Sha256 = sha != null && sha.StartsWith("sha256:") ? sha.Substring(7).ToLowerInvariant() : null
            };
        }
        throw new Exception("couldn't find the Windows installer in OBS's latest release.");
    }

    static bool DownloadAndInstallObs(string reason, Action<string> status)
    {
        ObsRelease r;
        try
        {
            status("Looking up the latest OBS Studio…");
            r = LatestObsRelease();
        }
        catch (Exception ex)
        {
            Util.Log("OBS lookup failed: " + ex);
            Process.Start("https://obsproject.com/download");
            status("Couldn't reach OBS's download site. Install OBS from obsproject.com (opened in your browser), then press Set up again.");
            return false;
        }
        if (!Ask(reason + " Download and install OBS Studio " + r.Version + " now?\n\nFile: " + r.Name + "\nFrom: github.com/obsproject (OBS's official releases)\nSize: " + (r.Size / 1048576) + " MB\n\nWindows will ask for permission to install it."))
        {
            status("OBS Studio is needed. Press Set up again when you're ready.");
            return false;
        }
        string path = Path.Combine(Path.GetTempPath(), r.Name);
        try
        {
            using (var wc = new WebClient())
            using (var finished = new ManualResetEvent(false))
            {
                Exception error = null;
                int lastPercent = -1;
                wc.Headers[HttpRequestHeader.UserAgent] = "obs-instant-replay";
                wc.DownloadProgressChanged += (o, e) =>
                {
                    if (e.ProgressPercentage == lastPercent) return;
                    lastPercent = e.ProgressPercentage;
                    status("Downloading OBS Studio " + r.Version + "… " + e.ProgressPercentage + "%");
                };
                wc.DownloadFileCompleted += (o, e) => { error = e.Error; finished.Set(); };
                wc.DownloadFileAsync(new Uri(r.Url), path);
                finished.WaitOne();
                if (error != null) throw error;
            }
            if (r.Sha256 != null)
            {
                string actual;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(path))
                    actual = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                if (actual != r.Sha256) throw new Exception("the download was damaged (checksum didn't match). Try again.");
            }
            status("Installing OBS Studio… accept the Windows prompt.");
            var psi = new ProcessStartInfo(path, "/S") { UseShellExecute = true, Verb = "runas" }; // /S = install without the wizard
            using (Process p = Process.Start(psi)) p.WaitForExit();
            Util.Log("installed OBS " + r.Version);
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            status("OBS wasn't installed because the Windows prompt was declined. Press Set up to try again.");
            return false;
        }
        catch (Exception ex)
        {
            Util.Log("OBS install failed: " + ex);
            status("Couldn't install OBS: " + ex.Message);
            return false;
        }
        finally { try { File.Delete(path); } catch { } }
    }

    static void SelfInstall()
    {
        Directory.CreateDirectory(Paths.InstallDir);
        string me = Path.GetFullPath(Application.ExecutablePath);
        if (string.Equals(me, Path.GetFullPath(Paths.Exe), StringComparison.OrdinalIgnoreCase)) return;
        Popup.CloseAll();
        StatusOverlay.CloseAll(); // OBS starts it again when it restarts
        for (int attempt = 0; ; attempt++)
        {
            try { File.Copy(me, Paths.Exe, true); return; }
            catch (IOException)
            {
                // a closing popup or status overlay may need a moment to let go of the file
                if (attempt >= 10) throw new Exception("Another OBS Instant Replay window is open. Close it, then try again.");
                Thread.Sleep(200);
            }
        }
    }

    static void BackupObs()
    {
        if (Directory.Exists(Paths.Backup) || !Directory.Exists(Paths.ObsConfig)) return;
        Directory.CreateDirectory(Paths.Backup);
        foreach (string f in new[] { "global.ini", "user.ini" })
        {
            string src = Path.Combine(Paths.ObsConfig, f);
            if (File.Exists(src)) File.Copy(src, Path.Combine(Paths.Backup, f));
        }
        string basic = Path.Combine(Paths.ObsConfig, "basic");
        if (!Directory.Exists(basic)) return;
        foreach (string file in Directory.GetFiles(basic, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(Paths.Backup, "basic", file.Substring(basic.Length + 1));
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(file, target, true);
        }
        Util.Log("backed up OBS settings to " + Paths.Backup);
    }

    // writes the profile, scene collection and OBS's own settings; returns the encoder it chose
    static string WriteObsConfig(Settings s, Version version)
    {
        Size canvas = DisplayInfo.PrimarySize();
        Size output = Calc.OutputSize(s.Resolution, canvas);
        string encoder = Encoders.Pick(s.Codec, s.KnownEncoders, version);
        int kbps = Calc.Kbps(s, output, encoder);
        int seconds = s.ReplayMinutes * 60;
        int bufferMb = Calc.ClipMb(kbps, seconds) * 13 / 10 + 256;
        Directory.CreateDirectory(s.SaveFolder);

        string profile = Path.Combine(Paths.ObsConfig, "basic", "profiles", Paths.ProfileDir);
        Directory.CreateDirectory(profile);
        var ini = new StringBuilder();
        ini.AppendLine("[General]").AppendLine("Name=" + Paths.ProfileName).AppendLine();
        ini.AppendLine("[Output]").AppendLine("Mode=Advanced").AppendLine("FilenameFormatting=%CCYY-%MM-%DD %hh-%mm-%ss").AppendLine();
        ini.AppendLine("[AdvOut]");
        ini.AppendLine("RecType=Standard");
        ini.AppendLine("RecFilePath=" + Ini.Escape(s.SaveFolder));
        ini.AppendLine("RecFormat2=hybrid_mp4");
        ini.AppendLine("RecEncoder=" + encoder);
        ini.AppendLine("RecTracks=63");
        ini.AppendLine("RecRB=true");
        ini.AppendLine("RecRBTime=" + seconds);
        ini.AppendLine("RecRBSize=" + bufferMb);
        ini.AppendLine("RecRBPrefix=Replay");
        ini.AppendLine("RecAudioEncoder=ffmpeg_aac");
        string[] trackNames = { "Everything", "No Discord (game + mic)", "Discord only", "Game only", "Mic only", "Spotify" };
        for (int i = 0; i < 6; i++) ini.AppendLine("Track" + (i + 1) + "Bitrate=160").AppendLine("Track" + (i + 1) + "Name=" + trackNames[i]);
        ini.AppendLine();
        ini.AppendLine("[Video]");
        ini.AppendLine("BaseCX=" + canvas.Width).AppendLine("BaseCY=" + canvas.Height);
        ini.AppendLine("OutputCX=" + output.Width).AppendLine("OutputCY=" + output.Height);
        ini.AppendLine("FPSType=1").AppendLine("FPSInt=" + s.Fps);
        ini.AppendLine("ScaleType=bicubic").AppendLine("ColorFormat=NV12").AppendLine("ColorSpace=709").AppendLine("ColorRange=Partial").AppendLine();
        ini.AppendLine("[Audio]").AppendLine("SampleRate=48000").AppendLine("ChannelSetup=Stereo").AppendLine();
        ini.AppendLine("[Hotkeys]");
        ini.AppendLine("OBSBasic.StartReplayBuffer=" + HotkeyMap.BindingJson(s.Hotkeys["ToggleReplay"]));
        ini.AppendLine("OBSBasic.StopReplayBuffer=" + HotkeyMap.BindingJson(s.Hotkeys["ToggleReplay"]));
        ini.AppendLine("OBSBasic.SaveReplayBuffer=" + HotkeyMap.BindingJson(s.Hotkeys["SaveReplay"]));
        ini.AppendLine("OBSBasic.StartRecording=" + HotkeyMap.BindingJson(s.Hotkeys["ToggleRecording"]));
        ini.AppendLine("OBSBasic.StopRecording=" + HotkeyMap.BindingJson(s.Hotkeys["ToggleRecording"]));
        File.WriteAllText(Path.Combine(profile, "basic.ini"), ini.ToString(), Util.Utf8);
        File.WriteAllText(Path.Combine(profile, "recordEncoder.json"), Encoders.SettingsJson(encoder, kbps), Util.Utf8);

        string scenes = Path.Combine(Paths.ObsConfig, "basic", "scenes");
        Directory.CreateDirectory(scenes);
        File.WriteAllText(Path.Combine(scenes, Paths.CollectionFile + ".json"), Collection.Build(s, canvas), Util.Utf8);

        // OBS 31 and newer keep these in user.ini, older versions in global.ini
        bool userIni = version.Major >= 31;
        string config = Path.Combine(Paths.ObsConfig, userIni ? "user.ini" : "global.ini");
        Ini.Set(config, "General", "FirstRun", "true", true); // skips OBS's first-run wizard
        Ini.Set(config, "Basic", "Profile", Paths.ProfileName, false);
        Ini.Set(config, "Basic", "ProfileDir", Paths.ProfileDir, false);
        Ini.Set(config, "Basic", "SceneCollection", Paths.CollectionName, false);
        Ini.Set(config, "Basic", "SceneCollectionFile", Paths.CollectionFile + (userIni ? ".json" : ""), false);
        Ini.Set(config, "BasicWindow", "SysTrayEnabled", "true", false);
        Ini.Set(config, "BasicWindow", "SysTrayWhenStarted", "true", false);
        Ini.Set(config, "BasicWindow", "SysTrayMinimizeToTray", "true", false);

        Util.Log(string.Format("wrote OBS config: {0}x{1} -> {2}x{3} @ {4} fps, {5} at {6} kbps, replay {7} s / {8} MB",
            canvas.Width, canvas.Height, output.Width, output.Height, s.Fps, encoder, kbps, seconds, bufferMb));
        return encoder;
    }

    static void WriteShortcuts(Settings s, string obsExe)
    {
        string startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        // OBS can only run once, so any other OBS startup shortcut would clash with ours
        foreach (string lnk in Directory.GetFiles(startup, "*.lnk"))
            if (Util.ShortcutTarget(lnk).EndsWith("obs64.exe", StringComparison.OrdinalIgnoreCase)) File.Delete(lnk);
        if (s.StartWithWindows)
            Util.MakeShortcut(Path.Combine(startup, "OBS Studio (Instant Replay).lnk"), obsExe, Obs.LaunchArgs(s), Path.GetDirectoryName(obsExe), "OBS Studio with Instant Replay, in the tray");
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        Util.MakeShortcut(Path.Combine(programs, "OBS Instant Replay.lnk"), Paths.Exe, "", Paths.InstallDir, "Change Instant Replay settings");
        string sendTo = Environment.GetFolderPath(Environment.SpecialFolder.SendTo);
        Util.MakeShortcut(Path.Combine(sendTo, "Export for admins.lnk"), Paths.Exe, "", Paths.InstallDir, "Copy of the clip without Discord audio");
    }

    public static bool Apply(Settings s, bool interactive, Action<string> status)
    {
        Util.Log("apply started");
        status("Checking OBS…");
        string exe = Obs.FindExe();
        if (exe == null)
        {
            if (!DownloadAndInstallObs("OBS Studio isn't installed yet. It's free and does the recording.", status)) return false;
            exe = Obs.FindExe();
            if (exe == null) { status("OBS didn't finish installing. Install it from obsproject.com, then press Set up again."); return false; }
        }
        Version version = Obs.GetVersion(exe);
        if (version < new Version(30, 2))
        {
            if (!Obs.Close(interactive)) { status("Exit OBS from the tray, then press Set up again."); return false; }
            if (!DownloadAndInstallObs("Your OBS Studio is version " + version + ", which is too old for this setup.", status)) return false;
            version = Obs.GetVersion(exe);
            if (version < new Version(30, 2)) { status("OBS is still version " + version + ". Update it from obsproject.com, then press Set up again."); return false; }
        }
        Util.Log("OBS " + version + " at " + exe);

        status("Installing OBS Instant Replay…");
        SelfInstall();
        File.WriteAllText(Paths.Lua, LuaScript.Text, Util.Utf8);
        List<string> fromLog = Encoders.FromLatestLog();
        if (fromLog.Count > 0) s.KnownEncoders = fromLog;

        List<string> active = Obs.ActiveOutputs();
        if (active.Count > 0 && interactive && !Ask("OBS has " + string.Join(" and ", active) + " running. Applying restarts OBS, which stops it (an unsaved replay is lost).\n\nContinue?"))
        {
            StatusOverlay.Start(); // installing closed it, and OBS keeps running
            status("Nothing changed.");
            return false;
        }
        status("Closing OBS…");
        if (!Obs.Close(interactive)) { status("Couldn't close OBS. Exit it from the tray, then press Apply again."); return false; }

        BackupObs();
        status("Writing OBS settings…");
        string encoder = WriteObsConfig(s, version);
        WriteShortcuts(s, exe);
        s.Save();

        status("Starting OBS…");
        DateTime launched = DateTime.Now;
        Obs.Launch(exe, s);
        List<string> available = Obs.WaitForEncoderList(launched, 45000);
        if (available.Count > 0)
        {
            s.KnownEncoders = available;
            s.Save();
            string best = Encoders.Pick(s.Codec, available, version);
            if (best != encoder)
            {
                // the guess was wrong for this PC: redo it with the encoder OBS actually has
                status("Switching to the right encoder…");
                Util.Log("encoder " + encoder + " not available, switching to " + best);
                if (Obs.Close(interactive))
                {
                    WriteObsConfig(s, version);
                    Obs.Launch(exe, s);
                }
            }
        }
        else Util.Log("could not read OBS's encoder list after launch");

        status("Done. OBS is running in your tray. Turn Instant Replay on with " + s.Hotkeys["ToggleReplay"] + ".");
        Util.Log("apply finished");
        return true;
    }
}

static class LuaScript
{
    public const string Text = @"-- OBS Instant Replay: on-screen popups and sounds for Instant Replay and recording.
-- Written by obs-instant-replay.exe; changes here are overwritten when settings are applied.
local obs = obslua
local ffi = require('ffi')
ffi.cdef[[
int MultiByteToWideChar(unsigned int cp, unsigned long flags, const char *s, int n, uint16_t *w, int wn);
void *ShellExecuteW(void *hwnd, const uint16_t *op, const uint16_t *file, const uint16_t *params, const uint16_t *dir, int show);
void *_wfopen(const uint16_t *name, const uint16_t *mode);
int fputs(const char *s, void *f);
int fclose(void *f);
]]
local shell32 = ffi.load('shell32')
local crt = ffi.load('msvcrt')

local function wide(s)
    local n = ffi.C.MultiByteToWideChar(65001, 0, s, -1, nil, 0)
    local buf = ffi.new('uint16_t[?]', n)
    ffi.C.MultiByteToWideChar(65001, 0, s, -1, buf, n)
    return buf
end

local function popup(kind, title, detail)
    local exe = script_path() .. 'obs-instant-replay.exe'
    local params = string.format('--popup %s ""%s"" ""%s""', kind, title, detail or '')
    -- 4 = show without taking focus from the game
    shell32.ShellExecuteW(nil, nil, wide(exe), wide(params), nil, 4)
end

local GAME_CAPTURES = { 'FiveM / GTA capture', 'VALORANT capture', 'Game Capture' }

-- true when the Game scene is live but no game capture has a picture (the desktop shows instead)
local function no_game_detected()
    local scene = obs.obs_frontend_get_current_scene()
    if scene == nil then return false end
    local name = obs.obs_source_get_name(scene)
    obs.obs_source_release(scene)
    if name ~= 'Game' then return false end
    for _, source_name in ipairs(GAME_CAPTURES) do
        local capture = obs.obs_get_source_by_name(source_name)
        if capture ~= nil then
            local width = obs.obs_source_get_width(capture)
            obs.obs_source_release(capture)
            if width > 0 then return false end
        end
    end
    return true
end

local function started(title, kind)
    if no_game_detected() then
        popup('warn', title, 'No game detected: recording your desktop')
    else
        popup(kind, title)
    end
end

local loaded = false -- no scene popup while OBS is still starting up

local function on_event(event)
    if event == obs.OBS_FRONTEND_EVENT_FINISHED_LOADING then
        loaded = true
    elseif event == obs.OBS_FRONTEND_EVENT_SCENE_CHANGED then
        if loaded then
            local scene = obs.obs_frontend_get_current_scene()
            if scene ~= nil then
                popup('on', obs.obs_source_get_name(scene) .. ' scene')
                obs.obs_source_release(scene)
            end
        end
    elseif event == obs.OBS_FRONTEND_EVENT_REPLAY_BUFFER_STARTED then
        started('Instant Replay on', 'on')
    elseif event == obs.OBS_FRONTEND_EVENT_REPLAY_BUFFER_STOPPED then
        popup('off', 'Instant Replay off')
    elseif event == obs.OBS_FRONTEND_EVENT_REPLAY_BUFFER_SAVED then
        popup('saved', 'Replay saved')
    elseif event == obs.OBS_FRONTEND_EVENT_RECORDING_STARTED then
        started('Recording started', 'rec')
    elseif event == obs.OBS_FRONTEND_EVENT_RECORDING_STOPPED then
        popup('saved', 'Recording saved')
    end
end

-- status icons: this script writes what is on to status.txt; obs-instant-replay.exe --status draws the icons
local last_status = nil

local function write_status(text)
    if text == last_status then return end
    local f = crt._wfopen(wide(script_path() .. 'status.txt'), wide('w'))
    if f == nil then return end
    crt.fputs(text, f)
    crt.fclose(f)
    last_status = text
end

-- the Mic/Aux source (output channel 3) counts as on when it is enabled and not muted
local function mic_on()
    local mic = obs.obs_get_output_source(3)
    if mic == nil then return false end
    local on = obs.obs_source_enabled(mic) and not obs.obs_source_muted(mic)
    obs.obs_source_release(mic)
    return on
end

local function check_status()
    write_status(string.format('replay=%d rec=%d mic=%d',
        obs.obs_frontend_replay_buffer_active() and 1 or 0,
        obs.obs_frontend_recording_active() and 1 or 0,
        mic_on() and 1 or 0))
end

function script_description()
    return 'OBS Instant Replay: on-screen popups, sounds and status icons for Instant Replay, recording and the mic.'
end

-- mute/unmute hotkey for the Mic/Aux source; its key is saved in this script's settings
local mic_hotkey = obs.OBS_INVALID_HOTKEY_ID

local function toggle_mic(pressed)
    if not pressed then return end
    local mic = obs.obs_get_output_source(3)
    if mic == nil then return end
    local muted = not obs.obs_source_muted(mic)
    obs.obs_source_set_muted(mic, muted)
    obs.obs_source_release(mic)
    if muted then popup('off', 'Mic muted') else popup('on', 'Mic on') end
    check_status()
end

function script_save(settings)
    local keys = obs.obs_hotkey_save(mic_hotkey)
    obs.obs_data_set_array(settings, 'mic_mute_hotkey', keys)
    obs.obs_data_array_release(keys)
end

function script_load(settings)
    mic_hotkey = obs.obs_hotkey_register_frontend('obs_instant_replay.toggle_mic', 'Mute/unmute mic', toggle_mic)
    local keys = obs.obs_data_get_array(settings, 'mic_mute_hotkey')
    obs.obs_hotkey_load(mic_hotkey, keys)
    obs.obs_data_array_release(keys)
    obs.obs_frontend_add_event_callback(on_event)
    check_status()
    obs.timer_add(check_status, 250)
    shell32.ShellExecuteW(nil, nil, wide(script_path() .. 'obs-instant-replay.exe'), wide('--status'), nil, 4)
    obs.script_log(obs.LOG_INFO, 'replay popups and status icons loaded')
end

function script_unload()
    obs.timer_remove(check_status)
    write_status('quit') -- OBS is closing: the status icons go away
end
";
}

// Small overlay notification: click-through, never takes focus, hidden from captures
class Popup : Form
{
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    const string WindowTitle = "ObsInstantReplayPopup";
    static System.Media.SoundPlayer player;

    readonly string title, detail;
    readonly Color accent;
    readonly bool capturable;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    int elapsed;

    public static void CloseAll()
    {
        IntPtr h;
        while ((h = FindWindow(null, WindowTitle)) != IntPtr.Zero)
        {
            PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
            Thread.Sleep(50);
            if (FindWindow(null, WindowTitle) == h) break;
        }
    }

    public static int Run(string[] args)
    {
        string kind = args[1];
        string titleText = args.Length > 2 ? args[2] : "";
        string detailText = args.Length > 3 ? args[3] : "";
        bool capturable = args.Contains("--capturable");
        Settings s = Settings.Load();
        if (!s.Popups && !s.Sounds) return 0;
        CloseAll(); // a newer popup replaces an older one
        if (s.Sounds) PlayCue(kind);
        if (s.Popups) Application.Run(new Popup(kind, titleText, detailText, capturable, s.StatusIcons));
        else Thread.Sleep(600); // let the sound finish
        return 0;
    }

    // short soft tones, built in memory so no sound files are needed
    static void PlayCue(string kind)
    {
        int[] notes;
        if (kind == "on") notes = new[] { 660, 880 };
        else if (kind == "off") notes = new[] { 880, 660 };
        else if (kind == "saved") notes = new[] { 880, 1175, 1568 };
        else if (kind == "rec") notes = new[] { 988, 988 };
        else if (kind == "warn") notes = new[] { 440, 440 };
        else return;
        const int rate = 44100, noteMs = 90;
        int perNote = rate * noteMs / 1000, total = perNote * notes.Length;
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + total * 2);
        w.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data")); w.Write(total * 2);
        for (int n = 0; n < notes.Length; n++)
            for (int i = 0; i < perNote; i++)
            {
                double fade = Math.Min(1.0, Math.Min(i, perNote - i) / (rate * 0.008)); // no clicks between notes
                w.Write((short)(5000 * fade * Math.Sin(2 * Math.PI * notes[n] * i / rate)));
            }
        ms.Position = 0;
        player = new System.Media.SoundPlayer(ms);
        player.Play();
    }

    Popup(string kind, string title, string detail, bool capturable, bool belowStatusIcons)
    {
        this.title = title;
        this.detail = detail;
        this.capturable = capturable;
        if (kind == "on" || kind == "saved") accent = Color.FromArgb(118, 185, 0);
        else if (kind == "rec") accent = Color.FromArgb(230, 57, 70);
        else if (kind == "warn") accent = Color.FromArgb(255, 176, 0);
        else accent = Color.FromArgb(150, 150, 150);

        Text = WindowTitle;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(24, 24, 24);
        DoubleBuffered = true;
        Size = new Size(380, 82);
        Rectangle screen = Screen.PrimaryScreen.Bounds;
        Location = new Point(screen.Right - Width - 24, screen.Top + (belowStatusIcons ? StatusOverlay.IconsBottom() + 12 : 24));
        Opacity = 0.95;

        int life = kind == "warn" ? 5000 : 2800;
        timer.Interval = 50;
        timer.Tick += delegate
        {
            elapsed += timer.Interval;
            // borderless games can put themselves on top, so keep reclaiming the top spot
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x2 | 0x1 | 0x10);
            if (elapsed > life) Opacity -= 0.1;
            if (Opacity <= 0.05) Close();
        };
        timer.Start();
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams p = base.CreateParams;
            // topmost, click-through, no taskbar/alt-tab entry, layered, never activated
            p.ExStyle |= 0x8 | 0x20 | 0x80 | 0x80000 | 0x8000000;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!capturable) SetWindowDisplayAffinity(Handle, 0x11); // excluded from screenshots and recordings
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var bar = new SolidBrush(accent))
        {
            g.FillRectangle(bar, 0, 0, 7, Height);
            g.FillEllipse(bar, 24, Height / 2 - 8, 16, 16);
        }
        using (var big = new Font("Segoe UI Semibold", 18, GraphicsUnit.Pixel))
        using (var small = new Font("Segoe UI", 14, GraphicsUnit.Pixel))
        using (var grey = new SolidBrush(Color.FromArgb(180, 180, 180)))
        {
            bool single = detail.Length == 0;
            g.DrawString(title, big, Brushes.White, 54, single ? 28 : 17);
            if (!single) g.DrawString(detail, small, grey, 55, 45);
        }
    }
}

// Tiny always-on-top icons in the top right corner, like NVIDIA's status indicator:
// a green replay arrow while Instant Replay is on, a red dot while recording, a mic while OBS's mic is on.
// Nothing shows for whatever is off. Click-through, never takes focus, hidden from captures.
// The OBS script starts it and writes status.txt ("replay=1 rec=0 mic=1", or "quit" when OBS closes).
class StatusOverlay : Form
{
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int Cx, Cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref POINT dstPos, ref SIZE size, IntPtr src, ref POINT srcPos, int key, ref BLENDFUNCTION blend, int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    const string WindowTitle = "ObsInstantReplayStatus";
    public static readonly string StatusFile = Path.Combine(Paths.InstallDir, "status.txt");
    static readonly Color Green = Color.FromArgb(118, 185, 0), Red = Color.FromArgb(230, 57, 70);

    readonly bool capturable, test;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    bool replay, rec, mic, enabled = true;
    DateTime settingsTime = DateTime.MinValue;
    string drawn;
    int ticks;

    static float DpiScale()
    {
        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
    }

    static int CornerGap { get { return (int)(14 * DpiScale()); } }
    static int IconSize { get { return (int)(26 * DpiScale()); } }

    // where the icons end, so popups can sit just below them
    public static int IconsBottom() { return CornerGap + IconSize; }

    public static int Run(string[] args)
    {
        bool created;
        using (var single = new Mutex(true, "Local\\ObsInstantReplayStatus", out created))
        {
            if (!created) return 0; // already running
            Application.EnableVisualStyles();
            Application.Run(new StatusOverlay(args.Contains("--capturable"), args.Contains("--test")));
        }
        return 0;
    }

    // starts the overlay if OBS is running (it does nothing if the overlay is already up)
    public static void Start()
    {
        if (Obs.Running() == null || !File.Exists(Paths.Exe)) return;
        try { Process.Start(new ProcessStartInfo(Paths.Exe, "--status") { UseShellExecute = false }); }
        catch (Exception ex) { Util.Log("couldn't start the status icons: " + ex.Message); }
    }

    public static void CloseAll()
    {
        IntPtr h = FindWindow(null, WindowTitle);
        if (h == IntPtr.Zero) return;
        PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
        for (int i = 0; i < 40 && FindWindow(null, WindowTitle) != IntPtr.Zero; i++) Thread.Sleep(50);
        Thread.Sleep(200); // the process exits just after its window
    }

    // capturable: show up in screenshots (for testing); test: keep running without OBS
    StatusOverlay(bool capturable, bool test)
    {
        this.capturable = capturable;
        this.test = test;
        Text = WindowTitle;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-32000, -32000);
        Size = new Size(1, 1);
        timer.Interval = 250;
        timer.Tick += delegate { Poll(); };
        Load += delegate { Poll(); timer.Start(); };
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams p = base.CreateParams;
            // topmost, click-through, no taskbar/alt-tab entry, layered (per-pixel alpha), never activated
            p.ExStyle |= 0x8 | 0x20 | 0x80 | 0x80000 | 0x8000000;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!capturable) SetWindowDisplayAffinity(Handle, 0x11); // excluded from screenshots and recordings
    }

    protected override void OnPaintBackground(PaintEventArgs e) { } // UpdateLayeredWindow does all the drawing
    protected override void OnPaint(PaintEventArgs e) { }

    void Poll()
    {
        ticks++;
        // OBS closed without saying so (crash, killed): go away too
        if (!test && ticks % 8 == 0 && Obs.Running() == null) { Close(); return; }
        try
        {
            DateTime t = File.Exists(Paths.SettingsFile) ? File.GetLastWriteTimeUtc(Paths.SettingsFile) : DateTime.MinValue;
            if (t != settingsTime) { settingsTime = t; enabled = Settings.Load().StatusIcons; }
            if (File.Exists(StatusFile))
            {
                string text = Util.ReadShared(StatusFile).Trim();
                if (text == "quit" && !test) { Close(); return; }
                if (text.StartsWith("replay="))
                {
                    replay = text.Contains("replay=1");
                    rec = text.Contains("rec=1");
                    mic = text.Contains("mic=1");
                }
            }
        }
        catch (IOException) { } // the script was writing the file; try again next tick
        Draw();
        // borderless games can put themselves on top, so keep reclaiming the top spot
        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x2 | 0x1 | 0x10);
    }

    void Draw()
    {
        var icons = new List<string>();
        if (enabled)
        {
            if (replay) icons.Add("replay");
            if (rec) icons.Add("rec");
            if (mic) icons.Add("mic");
        }
        Rectangle screen = Screen.PrimaryScreen.Bounds;
        int size = IconSize, gap = (int)(6 * DpiScale()), margin = CornerGap;
        string key = string.Join(",", icons) + "|" + size + "|" + screen;
        if (key == drawn) return;
        drawn = key;

        int width = Math.Max(1, icons.Count * size + Math.Max(0, icons.Count - 1) * gap);
        int height = icons.Count > 0 ? size : 1;
        using (var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                for (int i = 0; i < icons.Count; i++) DrawIcon(g, icons[i], new RectangleF(i * (size + gap), 0, size, size));
            }
            Present(bmp, new Point(screen.Right - margin - width, screen.Top + margin));
        }
    }

    static void DrawIcon(Graphics g, string icon, RectangleF r)
    {
        using (var back = new SolidBrush(Color.FromArgb(185, 18, 18, 18))) g.FillEllipse(back, r);
        float s = r.Width, cx = r.X + s / 2, cy = r.Y + s / 2;
        if (icon == "rec")
        {
            float d = s * 0.42f;
            using (var b = new SolidBrush(Red)) g.FillEllipse(b, cx - d / 2, cy - d / 2, d, d);
        }
        else if (icon == "replay")
        {
            // circular arrow, like a "rewind time" symbol
            float rad = s * 0.27f, start = 40, sweep = 280;
            using (var pen = new Pen(Green, s * 0.1f))
            {
                pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                g.DrawArc(pen, cx - rad, cy - rad, rad * 2, rad * 2, start, sweep);
            }
            double a = (start + sweep) * Math.PI / 180;
            float px = cx + rad * (float)Math.Cos(a), py = cy + rad * (float)Math.Sin(a);
            float tx = -(float)Math.Sin(a), ty = (float)Math.Cos(a); // direction the arc travels
            float nx = (float)Math.Cos(a), ny = (float)Math.Sin(a);  // away from the centre
            float len = s * 0.17f;
            using (var b = new SolidBrush(Green))
                g.FillPolygon(b, new[]
                {
                    new PointF(px + tx * len, py + ty * len),
                    new PointF(px + nx * len - tx * len * 0.25f, py + ny * len - ty * len * 0.25f),
                    new PointF(px - nx * len - tx * len * 0.25f, py - ny * len - ty * len * 0.25f),
                });
            float dot = s * 0.12f;
            using (var b = new SolidBrush(Green)) g.FillEllipse(b, cx - dot / 2, cy - dot / 2, dot, dot);
        }
        else if (icon == "mic")
        {
            float w = s * 0.2f, h = s * 0.36f, top = r.Y + s * 0.15f;
            using (var b = new SolidBrush(Color.White))
            using (var path = new System.Drawing.Drawing2D.GraphicsPath())
            {
                path.AddArc(cx - w / 2, top, w, w, 180, 180);
                path.AddArc(cx - w / 2, top + h - w, w, w, 0, 180);
                path.CloseFigure();
                g.FillPath(b, path);
            }
            using (var pen = new Pen(Color.White, s * 0.065f))
            {
                // the U-shaped holder, centred on the capsule's lower end with a gap around it
                float rad = s * 0.19f, holderY = top + h - w / 2;
                g.DrawArc(pen, cx - rad, holderY - rad, rad * 2, rad * 2, 0, 180);
                float stemTop = holderY + rad, stemBottom = r.Y + s * 0.81f;
                g.DrawLine(pen, cx, stemTop, cx, stemBottom);
                g.DrawLine(pen, cx - s * 0.12f, stemBottom, cx + s * 0.12f, stemBottom);
            }
        }
    }

    // puts the picture on screen with its transparency (anti-aliased edges, see-through background)
    void Present(Bitmap bmp, Point pos)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero), memDc = CreateCompatibleDC(screenDc);
        IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(memDc, hbmp);
        try
        {
            var size = new SIZE { Cx = bmp.Width, Cy = bmp.Height };
            var src = new POINT();
            var dst = new POINT { X = pos.X, Y = pos.Y };
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(hbmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}

static class AdminExport
{
    const string GyanUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
    public static bool Unattended;

    static void WithProgress(string message, Action<Action<string, int>> work)
    {
        var form = new Form
        {
            Text = "OBS Instant Replay", FormBorderStyle = FormBorderStyle.FixedDialog, ControlBox = false,
            StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(380, 90), Font = new Font("Segoe UI", 9f), TopMost = true
        };
        var label = new Label { Text = message, Location = new Point(16, 14), AutoSize = true };
        var bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Location = new Point(16, 44), Size = new Size(348, 20) };
        form.Controls.Add(label);
        form.Controls.Add(bar);
        // text plus a percentage, or -1 for "busy" with no percentage
        Action<string, int> progress = (text, percent) => form.BeginInvoke(new Action(() =>
        {
            label.Text = text;
            if (percent < 0) bar.Style = ProgressBarStyle.Marquee;
            else
            {
                bar.Style = ProgressBarStyle.Continuous;
                bar.Value = Math.Max(0, Math.Min(100, percent));
            }
        }));
        form.Shown += delegate
        {
            var t = new Thread(() =>
            {
                try { work(progress); }
                finally { form.BeginInvoke(new Action(form.Close)); }
            });
            t.IsBackground = true;
            t.Start();
        };
        Application.Run(form);
    }

    public class Download { public string Url, Name, Sha256; public long Size; }

    // gyan's official GitHub copy is usually much faster than gyan.dev, which is the fallback
    public static Download FindFfmpeg()
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        try
        {
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "obs-instant-replay";
                wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                var release = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                    wc.DownloadString("https://api.github.com/repos/GyanD/codexffmpeg/releases/latest"));
                foreach (object item in (System.Collections.ArrayList)release["assets"])
                {
                    var asset = (Dictionary<string, object>)item;
                    string name = (string)asset["name"];
                    object digest;
                    asset.TryGetValue("digest", out digest);
                    string sha = digest as string;
                    if (name.EndsWith("essentials_build.zip", StringComparison.OrdinalIgnoreCase) && sha != null && sha.StartsWith("sha256:"))
                        return new Download { Url = (string)asset["browser_download_url"], Name = name, Size = Convert.ToInt64(asset["size"]), Sha256 = sha.Substring(7).ToLowerInvariant() };
                }
            }
        }
        catch (Exception ex) { Util.Log("GitHub FFmpeg lookup failed, trying gyan.dev: " + ex.Message); }

        var d = new Download { Url = GyanUrl, Name = "ffmpeg-release-essentials.zip", Size = -1 };
        try
        {
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "obs-instant-replay";
                d.Sha256 = wc.DownloadString(GyanUrl + ".sha256").Trim().Split(' ', '\t')[0].ToLowerInvariant();
            }
            var req = (HttpWebRequest)WebRequest.Create(GyanUrl);
            req.Method = "HEAD";
            req.UserAgent = "obs-instant-replay";
            using (var resp = req.GetResponse()) d.Size = resp.ContentLength;
        }
        catch (Exception ex) { Util.Log("gyan.dev FFmpeg lookup failed: " + ex.Message); }
        return d;
    }

    static string EnsureFfmpeg()
    {
        if (File.Exists(Paths.Ffmpeg)) return Paths.Ffmpeg;
        Download d = FindFfmpeg();
        if (d.Sha256 == null)
        {
            MessageBox.Show("Couldn't reach the FFmpeg download site. Check your internet connection and try again.", "Export for admins", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        string sizeText = d.Size > 0 ? (d.Size / 1048576) + " MB" : "about 100 MB";
        string from = d.Url.Contains("github.com") ? "github.com/GyanD (official GitHub copy of the Windows build linked from ffmpeg.org)" : "gyan.dev (the Windows build linked from ffmpeg.org)";
        if (!Unattended && MessageBox.Show("Exporting needs FFmpeg, a free video tool. Download it now? This only happens once.\n\nFile: " + d.Name + "\nFrom: " + from + "\nSize: " + sizeText,
                "Export for admins", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return null;
        string zip = Path.Combine(Path.GetTempPath(), "obs-instant-replay-ffmpeg.zip");
        Exception error = null;
        WithProgress("Downloading FFmpeg…", progress =>
        {
            try
            {
                using (var wc = new WebClient())
                using (var finished = new ManualResetEvent(false))
                {
                    Exception downloadError = null;
                    int lastPercent = -1;
                    wc.Headers[HttpRequestHeader.UserAgent] = "obs-instant-replay";
                    wc.DownloadProgressChanged += (o, e) =>
                    {
                        if (e.ProgressPercentage == lastPercent) return;
                        lastPercent = e.ProgressPercentage;
                        long total = e.TotalBytesToReceive > 0 ? e.TotalBytesToReceive : d.Size;
                        progress(string.Format("Downloading FFmpeg… {0} of {1} MB ({2}%)", e.BytesReceived / 1048576, total / 1048576, e.ProgressPercentage), e.ProgressPercentage);
                    };
                    wc.DownloadFileCompleted += (o, e) => { downloadError = e.Error; finished.Set(); };
                    wc.DownloadFileAsync(new Uri(d.Url), zip);
                    finished.WaitOne();
                    if (downloadError != null) throw downloadError;
                }
                progress("Checking the download…", -1);
                string actual;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(zip))
                    actual = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                if (actual != d.Sha256) throw new Exception("the download was damaged (checksum didn't match). Try again.");
                using (ZipArchive archive = ZipFile.OpenRead(zip))
                {
                    ZipArchiveEntry entry = archive.Entries.FirstOrDefault(x => x.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase));
                    if (entry == null) throw new Exception("ffmpeg.exe wasn't in the download.");
                    Directory.CreateDirectory(Path.GetDirectoryName(Paths.Ffmpeg));
                    entry.ExtractToFile(Paths.Ffmpeg, true);
                }
                Util.Log("installed FFmpeg from " + d.Url);
            }
            catch (Exception ex) { error = ex; }
            finally { try { File.Delete(zip); } catch { } }
        });
        if (error != null)
        {
            Util.Log("ffmpeg download failed: " + error);
            MessageBox.Show("Couldn't download FFmpeg: " + error.Message, "Export for admins", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
        return Paths.Ffmpeg;
    }

    public static int Run(string[] files)
    {
        string ffmpeg = EnsureFfmpeg();
        if (ffmpeg == null) return 1;
        var done = new List<string>();
        var errors = new List<string>();
        WithProgress("Exporting for admins…", progress =>
        {
            foreach (string file in files)
            {
                string output = Path.Combine(Path.GetDirectoryName(file), Path.GetFileNameWithoutExtension(file) + " (for admins).mp4");
                // keep the video and only audio track 2 (game + mic, no Discord); copy, don't re-encode
                var psi = new ProcessStartInfo(ffmpeg, "-y -hide_banner -loglevel error -i \"" + file + "\" -map 0:v:0 -map 0:a:1 -c copy -movflags +faststart \"" + output + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    if (p.ExitCode == 0 && File.Exists(output)) done.Add(output);
                    else
                    {
                        Util.Log("export failed for " + file + ": " + err);
                        errors.Add(Path.GetFileName(file) + ": " + (err.Contains("matches no streams")
                            ? "this clip has no No Discord track (was it recorded before OBS Instant Replay?)"
                            : err.Trim()));
                        try { if (File.Exists(output)) File.Delete(output); } catch { }
                    }
                }
            }
        });
        foreach (string d in done) Util.Log("exported " + d);
        if (Unattended) return errors.Count == 0 ? 0 : 1;
        if (errors.Count > 0)
            MessageBox.Show("Some clips couldn't be exported:\n\n" + string.Join("\n", errors), "Export for admins", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        if (done.Count > 0) Process.Start("explorer.exe", "/select,\"" + done[0] + "\"");
        return errors.Count == 0 ? 0 : 1;
    }
}

// TextBox that records a key combination instead of text
class HotkeyBox : TextBox
{
    public HotkeyBox()
    {
        ReadOnly = true;
        BackColor = SystemColors.Window;
        ShortcutsEnabled = false;
        Cursor = Cursors.Hand;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        Keys key = keyData & Keys.KeyCode;
        if (key == Keys.Tab) return base.ProcessCmdKey(ref msg, keyData);
        if (key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu || key == Keys.LWin || key == Keys.RWin) return true;
        HotkeyMap.Key k = HotkeyMap.FromVk((int)key);
        if (k == null) { System.Media.SystemSounds.Beep.Play(); return true; }
        Text = HotkeyMap.Format((keyData & Keys.Control) != 0, (keyData & Keys.Alt) != 0, (keyData & Keys.Shift) != 0, k);
        OnTextChanged(EventArgs.Empty);
        return true;
    }
}

class SettingsForm : Form
{
    readonly Settings s;
    readonly NumericUpDown minutes = new NumericUpDown { Minimum = 1, Maximum = 20, Width = 70 };
    readonly ComboBox quality = Combo("Low", "Medium", "High", "Very high");
    readonly ComboBox resolution = Combo("720p", "1080p", "1440p", "Native");
    readonly ComboBox fps = Combo("30", "60", "120");
    readonly ComboBox codec = Combo("H.264 (plays everywhere)", "AV1 (smaller files)");
    readonly Label estimate = new Label { AutoSize = true, MaximumSize = new Size(430, 0), ForeColor = SystemColors.GrayText };
    readonly Label encoderInfo = new Label { AutoSize = true, MaximumSize = new Size(430, 0), ForeColor = SystemColors.GrayText };
    readonly TextBox folder = new TextBox { Width = 300 };
    readonly Dictionary<string, HotkeyBox> keys = new Dictionary<string, HotkeyBox>();
    readonly Dictionary<string, Label> keyNotes = new Dictionary<string, Label>();
    readonly CheckBox popups = new CheckBox { Text = "Show popups (top right)", AutoSize = true };
    readonly CheckBox sounds = new CheckBox { Text = "Play a short sound (also heard on the Everything track)", AutoSize = true };
    readonly CheckBox statusIcons = new CheckBox { Text = "Show status icons (top right) while Instant Replay, recording or the mic is on", AutoSize = true, MaximumSize = new Size(430, 0) };
    readonly CheckBox startup = new CheckBox { Text = "Start OBS with Windows, hidden in the tray", AutoSize = true };
    readonly CheckBox autoOn = new CheckBox { Text = "Turn Instant Replay on when OBS starts", AutoSize = true };
    readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(440, 0) };
    readonly Button apply = new Button { AutoSize = true, Padding = new Padding(12, 2, 12, 2) };
    readonly Version obsVersion;

    static ComboBox Combo(params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        c.Items.AddRange(items);
        return c;
    }

    public SettingsForm()
    {
        s = Settings.Load();
        string exe = Obs.FindExe();
        obsVersion = exe == null ? new Version(33, 0) : Obs.GetVersion(exe);
        if (s.KnownEncoders.Count == 0) s.KnownEncoders = Encoders.FromLatestLog();

        Text = "OBS Instant Replay";
        Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(10);

        var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        Controls.Add(root);

        if (!Settings.Exists())
            root.Controls.Add(new Label
            {
                AutoSize = true, MaximumSize = new Size(450, 0), Margin = new Padding(3, 3, 3, 10),
                Text = "This sets up OBS Studio as an instant replay recorder: press a key to save the last few minutes, with separate audio tracks for game, Discord, mic and Spotify. " +
                       "If you already use OBS, your own scenes and settings stay as they are and are backed up first."
            });
        if (exe == null)
            root.Controls.Add(new Label
            {
                AutoSize = true, MaximumSize = new Size(450, 0), Margin = new Padding(3, 0, 3, 10), ForeColor = Color.FromArgb(200, 90, 0),
                Text = "OBS Studio isn't installed yet. Set up will download it from OBS's official releases and install it first."
            });

        var replay = Section(root, "Instant Replay");
        Row(replay, "Replay length", Inline(minutes, new Label { Text = "minutes", AutoSize = true, Margin = new Padding(3, 6, 3, 3) }));
        Row(replay, "Quality", quality);
        Row(replay, "Resolution", resolution);
        Row(replay, "Frame rate", fps);
        Row(replay, "Format", codec);
        Row(replay, "", estimate);
        Row(replay, "", encoderInfo);

        var hk = Section(root, "Hotkeys (click a box, then press the keys)");
        string[,] names = { { "ToggleReplay", "Instant Replay on/off" }, { "SaveReplay", "Save replay" }, { "ToggleRecording", "Start/stop recording" }, { "GameScene", "Game scene" }, { "DesktopScene", "Desktop scene" }, { "ToggleMic", "Mute/unmute mic" } };
        for (int i = 0; i < names.GetLength(0); i++)
        {
            string id = names[i, 0];
            var box = new HotkeyBox { Width = 150, Text = s.Hotkeys[id] };
            var note = new Label { AutoSize = true, ForeColor = Color.FromArgb(200, 90, 0), Margin = new Padding(3, 6, 3, 3) };
            box.TextChanged += delegate { CheckKeys(); };
            keys[id] = box;
            keyNotes[id] = note;
            Row(hk, names[i, 1], Inline(box, note));
        }

        var clips = Section(root, "Clips");
        var browse = new Button { Text = "Browse…", AutoSize = true };
        browse.Click += delegate
        {
            using (var dlg = new FolderBrowserDialog { SelectedPath = folder.Text, Description = "Where should clips be saved?" })
                if (dlg.ShowDialog(this) == DialogResult.OK) folder.Text = dlg.SelectedPath;
        };
        Row(clips, "Save to", Inline(folder, browse));
        Row(clips, "", new Label
        {
            AutoSize = true, MaximumSize = new Size(430, 0), ForeColor = SystemColors.GrayText,
            Text = "To send a clip without Discord audio: right-click it, then Send to → Export for admins."
        });

        var behaviour = Section(root, "Behaviour");
        foreach (CheckBox c in new[] { popups, sounds, statusIcons, startup, autoOn }) Row(behaviour, "", c);

        var bottom = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(3, 8, 3, 3) };
        var close = new Button { Text = "Close", AutoSize = true, Padding = new Padding(12, 2, 12, 2) };
        close.Click += delegate { Close(); };
        bottom.Controls.Add(apply);
        bottom.Controls.Add(close);
        root.Controls.Add(bottom);
        root.Controls.Add(status);

        // fill in current values
        minutes.Value = Math.Max(1, Math.Min(20, s.ReplayMinutes));
        quality.SelectedItem = s.Quality;
        resolution.SelectedItem = s.Resolution;
        fps.SelectedItem = s.Fps.ToString();
        if (quality.SelectedIndex < 0) quality.SelectedItem = "High";
        if (resolution.SelectedIndex < 0) resolution.SelectedItem = "1080p";
        if (fps.SelectedIndex < 0) fps.SelectedItem = "60";
        codec.SelectedIndex = s.Codec == "AV1" ? 1 : 0;
        folder.Text = s.SaveFolder;
        popups.Checked = s.Popups;
        sounds.Checked = s.Sounds;
        statusIcons.Checked = s.StatusIcons;
        startup.Checked = s.StartWithWindows;
        autoOn.Checked = s.ReplayOnStart;
        apply.Text = Settings.Exists() ? "Apply" : "Set up";
        AcceptButton = null;

        EventHandler update = delegate { UpdateEstimate(); };
        minutes.ValueChanged += update;
        quality.SelectedIndexChanged += update;
        resolution.SelectedIndexChanged += update;
        fps.SelectedIndexChanged += update;
        codec.SelectedIndexChanged += update;
        apply.Click += delegate { DoApply(); };
        UpdateEstimate();
        CheckKeys();
        Installer.SetOwner(this);
        Load += delegate { EqualizeSections(root); };
    }

    // give every section the width of the widest one
    static void EqualizeSections(Control root)
    {
        var boxes = root.Controls.OfType<GroupBox>().ToList();
        int width = boxes.Max(b => b.Width);
        foreach (GroupBox b in boxes) b.MinimumSize = new Size(width, 0);
    }

    static TableLayoutPanel Section(Control parent, string title)
    {
        var box = new GroupBox { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8), Margin = new Padding(3, 3, 3, 6), MinimumSize = new Size(460, 0) };
        var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        box.Controls.Add(table);
        parent.Controls.Add(box);
        return table;
    }

    static void Row(TableLayoutPanel table, string label, Control control)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, row);
        table.Controls.Add(control, 1, row);
    }

    static FlowLayoutPanel Inline(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        p.Controls.AddRange(controls);
        return p;
    }

    void ReadInto(Settings target)
    {
        target.ReplayMinutes = (int)minutes.Value;
        target.Quality = (string)quality.SelectedItem;
        target.Resolution = (string)resolution.SelectedItem;
        target.Fps = int.Parse((string)fps.SelectedItem);
        target.Codec = codec.SelectedIndex == 1 ? "AV1" : "H.264";
        target.SaveFolder = folder.Text.Trim();
        target.Popups = popups.Checked;
        target.Sounds = sounds.Checked;
        target.StatusIcons = statusIcons.Checked;
        target.StartWithWindows = startup.Checked;
        target.ReplayOnStart = autoOn.Checked;
        foreach (var kv in keys) target.Hotkeys[kv.Key] = kv.Value.Text;
    }

    void UpdateEstimate()
    {
        if (quality.SelectedIndex < 0 || resolution.SelectedIndex < 0 || fps.SelectedIndex < 0) return;
        var probe = new Settings { KnownEncoders = s.KnownEncoders };
        ReadInto(probe);
        Size canvas = DisplayInfo.PrimarySize();
        Size output = Calc.OutputSize(probe.Resolution, canvas);
        string encoder = Encoders.Pick(probe.Codec, s.KnownEncoders, obsVersion);
        int kbps = Calc.Kbps(probe, output, encoder);
        double gb = Calc.ClipMb(kbps, probe.ReplayMinutes * 60) / 1024.0;
        string text = string.Format("{0}x{1} at {2} Mbps. Each saved clip is about {3:0.0} GB, and Instant Replay keeps about the same in memory while it's on.",
            output.Width, output.Height, kbps / 1000.0, gb);
        if (gb * 1.3 > Util.RamGb() * 0.25) text += " That's a lot of this PC's memory: pick a shorter length or lower quality.";
        estimate.Text = text;
        bool av1Unavailable = s.KnownEncoders.Count > 0 && !Encoders.HasAv1(s.KnownEncoders);
        encoderInfo.Text = "Encoder: " + Encoders.Describe(encoder)
            + (s.KnownEncoders.Count == 0 ? " (best guess until OBS has run once)" : "")
            + (probe.Codec == "AV1" && av1Unavailable ? ". This graphics card can't record AV1, so H.264 is used." : "")
            + (probe.Codec == "AV1" ? " AV1 clips may not play on some phones and older PCs." : "");
    }

    bool CheckKeys()
    {
        bool ok = true;
        foreach (var kv in keys)
        {
            string text = kv.Value.Text;
            string note = "";
            if (HotkeyMap.Parse(text) == null) { note = "Pick a key"; ok = false; }
            else if (keys.Count(o => o.Value.Text == text) > 1) { note = "Used twice"; ok = false; }
            else if (HotkeyMap.TakenByOtherProgram(text)) note = "Another program uses this";
            keyNotes[kv.Key].Text = note;
        }
        return ok;
    }

    void DoApply()
    {
        if (!CheckKeys()) { status.Text = "Fix the hotkeys marked above first."; return; }
        if (folder.Text.Trim() == "") { status.Text = "Pick a folder for clips."; return; }
        ReadInto(s);
        apply.Enabled = false;
        var worker = new Thread(() =>
        {
            bool success = false;
            try { success = Installer.Apply(s, true, msg => BeginInvoke(new Action(() => status.Text = msg))); }
            catch (Exception ex)
            {
                Util.Log(ex.ToString());
                BeginInvoke(new Action(() => status.Text = "Something went wrong: " + ex.Message));
            }
            BeginInvoke(new Action(() =>
            {
                apply.Enabled = true;
                if (success) apply.Text = "Apply";
                UpdateEstimate();
            }));
        });
        worker.IsBackground = true;
        worker.Start();
    }

    public static void Screenshot(string path)
    {
        using (var form = new SettingsForm())
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-4000, -4000);
            form.Show();
            Application.DoEvents();
            using (var bmp = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            form.Close();
        }
    }
}
