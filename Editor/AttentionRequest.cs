using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace AgentCoordination
{
    /// <summary>
    /// Draws a person's eye to the Editor when it isn't the app in front: a system notification, and the Editor's
    /// taskbar button flashing (Windows) or its Dock icon bouncing (macOS) until they switch to it. Linux gets the
    /// notification only, through <c>notify-send</c> where the desktop has it. Nothing happens while the Editor is in
    /// front, and anything that goes wrong is only logged.
    /// </summary>
    internal static class AttentionRequest
    {
        const string k_Marker = "[AgentCoordination]";

        /// <summary>Asks for the person's attention with <paramref name="message"/>, unless the Editor is in front.</summary>
        public static void Request(string title, string message)
        {
            if (InternalEditorUtility.isApplicationActive)
                return;
            try
            {
                switch (Application.platform)
                {
                    case RuntimePlatform.WindowsEditor:
                        FlashTaskbarButton();
                        ShowWindowsNotification(title, message);
                        break;
                    case RuntimePlatform.OSXEditor:
                        BounceDockIcon();
                        Run("osascript", "-e " + Quote($"display notification {AppleScriptString(message)} with title {AppleScriptString(title)}"));
                        break;
                    case RuntimePlatform.LinuxEditor:
                        Run("notify-send", $"-a Unity {Quote(title)} {Quote(message)}");
                        break;
                }
            }
            catch (Exception e)
            {
                Debug.Log($"{k_Marker} Couldn't ask for your attention ({e.GetType().Name}: {e.Message}).");
            }
        }

        // ---- Windows -------------------------------------------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        struct FlashInfo
        {
            public uint Size;
            public IntPtr Window;
            public uint Flags;
            public uint Count;
            public uint Timeout;
        }

        // Caption and taskbar button, until the window comes to the front.
        const uint k_FlashAll = 3;
        const uint k_FlashUntilForeground = 12;

        [DllImport("user32.dll")]
        static extern bool FlashWindowEx(ref FlashInfo info);

        static void FlashTaskbarButton()
        {
            using var process = Process.GetCurrentProcess();
            var window = process.MainWindowHandle;
            if (window == IntPtr.Zero)
                return;
            var info = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(),
                Window = window,
                Flags = k_FlashAll | k_FlashUntilForeground
            };
            FlashWindowEx(ref info);
        }

        // A toast from Windows PowerShell, under its own app id (an app needs one to show a toast, and the Editor has none).
        static void ShowWindowsNotification(string title, string message)
        {
            string xml = $"<toast><visual><binding template='ToastGeneric'><text>{SecurityElement.Escape(title)}</text><text>{SecurityElement.Escape(message)}</text></binding></visual></toast>";
            string script =
                "[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null;" +
                "[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null;" +
                "$xml = New-Object Windows.Data.Xml.Dom.XmlDocument;" +
                $"$xml.LoadXml('{xml.Replace("'", "''")}');" +
                "$toast = New-Object Windows.UI.Notifications.ToastNotification $xml;" +
                "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe').Show($toast)";
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            Run("powershell", $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}");
        }

        // ---- macOS ---------------------------------------------------------------------------------------------------

        const string k_ObjectiveC = "/usr/lib/libobjc.dylib";
        // NSCriticalRequest: bounces until the app is brought to the front.
        const long k_CriticalRequest = 0;

        [DllImport(k_ObjectiveC)]
        static extern IntPtr objc_getClass(string name);

        [DllImport(k_ObjectiveC)]
        static extern IntPtr sel_registerName(string name);

        [DllImport(k_ObjectiveC, EntryPoint = "objc_msgSend")]
        static extern IntPtr SendMessage(IntPtr receiver, IntPtr selector);

        [DllImport(k_ObjectiveC, EntryPoint = "objc_msgSend")]
        static extern long SendMessage(IntPtr receiver, IntPtr selector, long argument);

        static void BounceDockIcon()
        {
            var app = SendMessage(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
            if (app != IntPtr.Zero)
                SendMessage(app, sel_registerName("requestUserAttention:"), k_CriticalRequest);
        }

        static string AppleScriptString(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        // ---- All -----------------------------------------------------------------------------------------------------

        // One command-line argument, quoted for the process's own parsing.
        static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        // Started and left to finish by itself; a missing program (no notify-send) only means no notification.
        static void Run(string program, string arguments)
        {
            var start = new ProcessStartInfo(program, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath()
            };
            using var process = Process.Start(start);
        }
    }
}
