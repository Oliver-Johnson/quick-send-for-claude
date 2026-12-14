// ---------------------------------------------------------------------------
// Hyprland, and the scale the app draws at.
//
// Avalonia draws through X11, which on Hyprland means Xwayland. Two things the
// X11 view of the desktop can't give us there, Hyprland's own socket can:
//
// - Which window you were in, so that hiding the box gives it back the
//   keyboard. X11 can't see Wayland apps (TeXstudio, a PDF viewer), so without
//   this focus is left on nothing, and a fullscreen window behind the box
//   doesn't get it back until it's clicked.
// - Each display's scale. With xwayland:force_zero_scaling (Omarchy's default)
//   X11 apps draw at the display's real pixels and must scale themselves, and
//   Avalonia would otherwise draw at 100%: small, with soft-looking text on a
//   150% or 200% display.
//
// On top of the display's scale goes the size chosen in the tray menu (or
// with --size), which works on every desktop.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace ClaudeQuickSend
{
    internal static class Hyprland
    {
        private static string Signature
        {
            get { return Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE"); }
        }

        public static bool IsRunning
        {
            get { return Session.IsLinux && !string.IsNullOrEmpty(Signature); }
        }

        // Sends one request on Hyprland's socket, as hyprctl does ("j/monitors",
        // "dispatch ..."), and returns the answer, or null if there isn't one.
        private static string Request(string request)
        {
            if (!IsRunning) return null;
            try
            {
                string runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
                var paths = new List<string>();
                if (!string.IsNullOrEmpty(runtime)) paths.Add(Path.Combine(runtime, "hypr", Signature, ".socket.sock"));
                paths.Add(Path.Combine("/tmp/hypr", Signature, ".socket.sock")); // older Hyprland
                foreach (string path in paths)
                {
                    if (!File.Exists(path)) continue;
                    using (var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
                    {
                        s.ReceiveTimeout = 1000;
                        s.SendTimeout = 1000;
                        s.Connect(new UnixDomainSocketEndPoint(path));
                        s.Send(Encoding.UTF8.GetBytes(request));
                        var answer = new MemoryStream();
                        var buffer = new byte[8192];
                        int n;
                        while ((n = s.Receive(buffer)) > 0) answer.Write(buffer, 0, n);
                        return Encoding.UTF8.GetString(answer.ToArray());
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static JsonDocument Json(string request)
        {
            string answer = Request(request);
            if (string.IsNullOrEmpty(answer)) return null;
            try
            {
                return JsonDocument.Parse(answer);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // The window you're in, as its Hyprland address, if it isn't one of
        // ours; null otherwise.
        public static string ForeignActiveWindow()
        {
            using (JsonDocument doc = Json("j/activewindow"))
            {
                if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                JsonElement root = doc.RootElement;
                JsonElement pid, address;
                if (root.TryGetProperty("pid", out pid) && pid.ValueKind == JsonValueKind.Number &&
                    pid.GetInt64() == Environment.ProcessId) return null;
                if (!root.TryGetProperty("address", out address) || address.ValueKind != JsonValueKind.String) return null;
                string a = address.GetString();
                return string.IsNullOrEmpty(a) ? null : a;
            }
        }

        // Gives the keyboard to a window. Hyprland 0.55 and later take Lua; the
        // older form is the fallback.
        public static void Focus(string address)
        {
            if (string.IsNullOrEmpty(address) || address.IndexOfAny(new[] { '"', '\'', ' ', '\n' }) >= 0) return;
            // Only a window you can see: the box follows you between
            // workspaces, and hiding it shouldn't take you back.
            if (!IsOnScreen(address)) return;
            string answer = Request("dispatch hl.dsp.focus({ window = \"address:" + address + "\" })");
            if (answer != null && answer.Trim() == "ok") return;
            Request("dispatch focuswindow address:" + address);
        }

        // Whether the window is open on a workspace that some display shows.
        private static bool IsOnScreen(string address)
        {
            var shown = new HashSet<long>();
            using (JsonDocument monitors = Json("j/monitors"))
            {
                if (monitors == null || monitors.RootElement.ValueKind != JsonValueKind.Array) return false;
                foreach (JsonElement m in monitors.RootElement.EnumerateArray())
                {
                    foreach (string key in new[] { "activeWorkspace", "specialWorkspace" })
                    {
                        JsonElement ws, id;
                        if (m.TryGetProperty(key, out ws) && ws.ValueKind == JsonValueKind.Object &&
                            ws.TryGetProperty("id", out id) && id.ValueKind == JsonValueKind.Number && id.GetInt64() != 0)
                        {
                            shown.Add(id.GetInt64());
                        }
                    }
                }
            }
            using (JsonDocument clients = Json("j/clients"))
            {
                if (clients == null || clients.RootElement.ValueKind != JsonValueKind.Array) return false;
                foreach (JsonElement c in clients.RootElement.EnumerateArray())
                {
                    JsonElement a, ws, id;
                    if (c.TryGetProperty("address", out a) && a.ValueKind == JsonValueKind.String && a.GetString() == address)
                    {
                        return c.TryGetProperty("workspace", out ws) && ws.ValueKind == JsonValueKind.Object &&
                               ws.TryGetProperty("id", out id) && id.ValueKind == JsonValueKind.Number && shown.Contains(id.GetInt64());
                    }
                }
            }
            return false;
        }

        // Whether X11 apps draw at the displays' real pixels (and so must scale
        // themselves) rather than being scaled up by Hyprland.
        public static bool XwaylandZeroScaling()
        {
            using (JsonDocument doc = Json("j/getoption xwayland:force_zero_scaling"))
            {
                if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                {
                    if (p.Name == "option" || p.Name == "set") continue;
                    if (p.Value.ValueKind == JsonValueKind.True) return true;
                    if (p.Value.ValueKind == JsonValueKind.Number && p.Value.GetDouble() != 0) return true;
                }
                return false;
            }
        }

        // Each display's name and scale.
        public static List<KeyValuePair<string, double>> MonitorScales()
        {
            var list = new List<KeyValuePair<string, double>>();
            using (JsonDocument doc = Json("j/monitors"))
            {
                if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Array) return list;
                foreach (JsonElement m in doc.RootElement.EnumerateArray())
                {
                    JsonElement name, scale;
                    if (m.TryGetProperty("name", out name) && name.ValueKind == JsonValueKind.String &&
                        m.TryGetProperty("scale", out scale) && scale.ValueKind == JsonValueKind.Number)
                    {
                        list.Add(new KeyValuePair<string, double>(name.GetString(), scale.GetDouble()));
                    }
                }
            }
            return list;
        }
    }

    // The scale Avalonia draws at: the display's, times the chosen size. Set
    // through Avalonia's own environment variables before it starts, unless
    // you've set one of them yourself.
    internal static class DisplayScale
    {
        public const string ScreenFactors = "AVALONIA_SCREEN_SCALE_FACTORS";
        public const string GlobalFactor = "AVALONIA_GLOBAL_SCALE_FACTOR";

        // The sizes offered, in percent.
        public static readonly int[] Sizes = { 100, 115, 130, 150 };

        // True if the variables were set here (so a restart shouldn't pass
        // them on as if they were yours).
        public static bool SetHere { get; private set; }

        public static bool IsSize(int percent)
        {
            return Array.IndexOf(Sizes, percent) >= 0;
        }

        public static void Apply(int sizePercent)
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ScreenFactors)) ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(GlobalFactor))) return;
            double size = (IsSize(sizePercent) ? sizePercent : 100) / 100.0;

            if (Hyprland.IsRunning)
            {
                if (Hyprland.XwaylandZeroScaling())
                {
                    var parts = new List<string>();
                    foreach (var m in Hyprland.MonitorScales())
                    {
                        parts.Add(m.Key + "=" + Format(m.Value * size));
                    }
                    if (parts.Count > 0)
                    {
                        Set(ScreenFactors, string.Join(";", parts));
                        return;
                    }
                }
                // Hyprland scales X11 apps itself: only the size is ours to add.
                if (size != 1) Set(GlobalFactor, Format(size));
                return;
            }

            // Other desktops tell X11 apps their scale through Xft.dpi, which
            // Avalonia follows; the size only needs adding when it isn't 100%.
            if (size == 1) return;
            Set(GlobalFactor, Format(XftScale() * size));
        }

        private static void Set(string name, string value)
        {
            Environment.SetEnvironmentVariable(name, value);
            SetHere = true;
        }

        private static string Format(double v)
        {
            return Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);
        }

        // The desktop's scale from Xft.dpi (96 is 100%), or 1 if it isn't set.
        private static double XftScale()
        {
            if (!Session.HasX11) return 1;
            IntPtr display = IntPtr.Zero;
            try
            {
                display = XOpenDisplay(IntPtr.Zero);
                if (display == IntPtr.Zero) return 1;
                string resources = Marshal.PtrToStringAnsi(XResourceManagerString(display));
                if (resources == null) return 1;
                foreach (string line in resources.Split('\n'))
                {
                    if (!line.StartsWith("Xft.dpi:", StringComparison.Ordinal)) continue;
                    double dpi;
                    if (double.TryParse(line.Substring(8).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out dpi) && dpi > 0)
                    {
                        return dpi / 96.0;
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                if (display != IntPtr.Zero) XCloseDisplay(display);
            }
            return 1;
        }

        [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr name);
        [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);
        [DllImport("libX11.so.6")] private static extern IntPtr XResourceManagerString(IntPtr display);
    }
}
