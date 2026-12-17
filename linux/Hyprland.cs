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

    // The scale Avalonia draws at: the display's, times the chosen size.
    //
    // Avalonia takes its scale from, first to last: its own variables
    // (AVALONIA_SCREEN_SCALE_FACTORS, AVALONIA_GLOBAL_SCALE_FACTOR), which
    // replace everything else; Qt's (QT_SCREEN_SCALE_FACTORS, with
    // QT_SCALE_FACTOR multiplying it); and Xft.dpi, through which GNOME,
    // Cinnamon, XFCE and others give X11 apps their scale. QT_SCALE_FACTOR
    // also multiplies a scale from Xft.dpi. So:
    //
    // - On Hyprland, which gives X11 apps no scale, each display's scale
    //   times the size goes in AVALONIA_SCREEN_SCALE_FACTORS.
    // - Elsewhere the size goes in QT_SCALE_FACTOR (times any value it
    //   already had), on top of whatever scale the desktop gives.
    //
    // Nothing is changed if you've set an AVALONIA_ scale yourself. The
    // variables are put back once Avalonia has read them (Restore), so the
    // programs the app starts (Claude Code, your editor) don't inherit them.
    internal static class DisplayScale
    {
        public const string ScreenFactors = "AVALONIA_SCREEN_SCALE_FACTORS";
        public const string GlobalFactor = "AVALONIA_GLOBAL_SCALE_FACTOR";
        public const string QtFactor = "QT_SCALE_FACTOR";

        // The sizes offered, in percent.
        public static readonly int[] Sizes = { 100, 115, 130, 150 };

        // The values the variables had before Apply, to put back.
        private static readonly Dictionary<string, string> original = new Dictionary<string, string>();

        public static bool IsSize(int percent)
        {
            return Array.IndexOf(Sizes, percent) >= 0;
        }

        public static void Apply(int sizePercent)
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ScreenFactors)) ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(GlobalFactor))) return;
            double size = (IsSize(sizePercent) ? sizePercent : 100) / 100.0;

            if (Hyprland.IsRunning && Hyprland.XwaylandZeroScaling())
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

            if (size == 1) return;
            double qt;
            string had = Environment.GetEnvironmentVariable(QtFactor);
            if (!double.TryParse(had, NumberStyles.Float, CultureInfo.InvariantCulture, out qt) || qt <= 0) qt = 1;
            Set(QtFactor, Format(qt * size));
        }

        // Puts the variables back as they were before Apply.
        public static void Restore()
        {
            foreach (var pair in original)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
            original.Clear();
        }

        private static void Set(string name, string value)
        {
            if (!original.ContainsKey(name)) original[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        private static string Format(double v)
        {
            return Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
