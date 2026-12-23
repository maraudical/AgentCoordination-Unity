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

        // A toast under the running Editor's own app id, so it shows Unity's name and icon: the Start menu entry Unity's
        // installer adds for each Editor version, found by its path (an id like "{FOLDERID_ProgramFiles}\Unity\...\Unity.exe",
        // or the full path). An Editor without one (copied somewhere by hand) falls back to Windows PowerShell's id, since
        // a toast needs an app id and the Editor has no other. Clicking it does nothing: Windows hands the click to the
        // Editor, which has no handler for it; the flashing taskbar button is the way back.
        static void ShowWindowsNotification(string title, string message)
        {
            string xml = $"<toast><visual><binding template='ToastGeneric'><text>{SecurityElement.Escape(title)}</text><text>{SecurityElement.Escape(message)}</text></binding></visual></toast>";
            string script = k_ToastScript
                .Replace("__EDITOR__", EditorApplication.applicationPath.Replace('/', '\\').Replace("'", "''"))
                .Replace("__XML__", xml.Replace("'", "''"));
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            Run("powershell", $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}");
        }

        const string k_ToastScript = @"
$editor = '__EDITOR__'
$known = @{ '{6D809377-6AF0-444B-8957-A3773F02200E}' = [Environment]::GetFolderPath('ProgramFiles'); '{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}' = [Environment]::GetFolderPath('ProgramFilesX86') }
$id = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe'
try {
    foreach ($app in Get-StartApps) {
        $path = [string]$app.AppID
        foreach ($folder in $known.Keys) { if ($path.StartsWith($folder)) { $path = $known[$folder] + $path.Substring($folder.Length) } }
        if ($path -ieq $editor) { $id = $app.AppID; break }
    }
} catch { }
[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
$xml = New-Object Windows.Data.Xml.Dom.XmlDocument
$xml.LoadXml('__XML__')
$toast = New-Object Windows.UI.Notifications.ToastNotification $xml
[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($id).Show($toast)
";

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
