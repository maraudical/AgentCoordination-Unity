using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace AgentCoordination.Tests
{
    /// <summary>
    /// The shell side: the edit guard as each agent tool calls it, and messages passed between the recovery script and
    /// the Editor. Each test runs PowerShell on a scratch project of its own.
    /// </summary>
    [UnityPlatform(RuntimePlatform.WindowsEditor)]
    public class RecoveryScriptTests
    {
        string m_Project;
        string m_SavedMessages;
        string m_SavedEvents;

        [SetUp]
        public void MakeProject()
        {
            m_Project = Path.GetFullPath(Path.Combine("Temp", "RecoveryScriptTests", Path.GetRandomFileName()));
            Directory.CreateDirectory(Path.Combine(m_Project, "Assets"));
            Directory.CreateDirectory(Path.Combine(m_Project, "ProjectSettings"));
            Directory.CreateDirectory(Path.Combine(m_Project, "Temp", "EditClaims"));
            File.WriteAllText(Path.Combine(m_Project, "Temp", "EditClaims", "Physics.claim"), "Assets/Scripts/Player.cs\nAssets/Art/\n");
            m_SavedMessages = AgentMessages.s_Folder;
            m_SavedEvents = EventLog.s_Path;
            AgentMessages.s_Folder = Path.Combine(m_Project, AgentMessages.Folder);
            EventLog.s_Path = Path.Combine(m_Project, EventLog.FilePath);
        }

        [TearDown]
        public void DeleteProject()
        {
            AgentMessages.s_Folder = m_SavedMessages;
            EventLog.s_Path = m_SavedEvents;
            if (Directory.Exists(m_Project))
                Directory.Delete(m_Project, true);
        }

        [Test]
        public void GuardRefusesAnEditToAnotherSessionsClaim()
        {
            var result = Guard("hook", Call("s1", "Edit", $"{{\"file_path\":{Json(Path.Combine(m_Project, "Assets", "Scripts", "Player.cs"))}}}"));
            Assert.That(result.ExitCode, Is.EqualTo(2));
            Assert.That(result.Error, Does.Contain("Physics"));
            Assert.That(EventLog.ReadRecent()[^1].Kind, Is.EqualTo("guard.refused"));
        }

        [Test]
        public void GuardLetsAnEditToAnUnclaimedFileThrough()
        {
            var result = Guard("hook", Call("s1", "Write", "{\"file_path\":\"Assets/Scripts/Enemy.cs\"}"));
            Assert.That(result.ExitCode, Is.EqualTo(0));
        }

        [Test]
        public void ClaimantIsLetThroughOnceItHasTouchedItsClaim()
        {
            Assert.That(Guard("hook", Call("s2", "Bash", "{\"command\":\"touch \\\"Temp/EditClaims/Physics.claim\\\"\"}")).ExitCode, Is.EqualTo(0));
            Assert.That(Guard("hook", Call("s2", "Edit", "{\"file_path\":\"Assets/Art/Hero.mat\"}")).ExitCode, Is.EqualTo(0));
            Assert.That(Guard("hook", Call("s3", "Edit", "{\"file_path\":\"Assets/Art/Hero.mat\"}")).ExitCode, Is.EqualTo(2), "Another session is still refused.");
        }

        [Test]
        public void GuardReadsCodexPatchesAndShellRedirects()
        {
            string patch = Json("*** Begin Patch\n*** Update File: Assets/Scripts/Player.cs\n@@\n-a\n+b\n*** End Patch");
            Assert.That(Guard("hook", Call("c1", "apply_patch", $"{{\"command\":{patch}}}")).ExitCode, Is.EqualTo(2));
            Assert.That(Guard("hook", Call("b1", "Bash", "{\"command\":\"echo x > Assets/Scripts/Player.cs\"}")).ExitCode, Is.EqualTo(2));
            Assert.That(Guard("hook", Call("b1", "Bash", "{\"command\":\"cat Assets/Scripts/Player.cs > /dev/null\"}")).ExitCode, Is.EqualTo(0));
        }

        [Test]
        public void TextFedToAProgramIsntTakenForWrites()
        {
            string heredoc = Json("python - <<'EOF'\nprint('x > Assets/Scripts/Player.cs')\nEOF\necho done");
            Assert.That(Guard("hook", Call("h1", "Bash", $"{{\"command\":{heredoc}}}")).ExitCode, Is.EqualTo(0));
            string after = Json("python - <<'EOF'\nx\nEOF\necho hi > Assets/Scripts/Player.cs");
            Assert.That(Guard("hook", Call("h1", "Bash", $"{{\"command\":{after}}}")).ExitCode, Is.EqualTo(2), "A write after the heredoc still counts.");
        }

        [Test]
        public void PlaceholderClaimNamesNobody()
        {
            Guard("hook", Call("p1", "Bash", "{\"command\":\"touch \\\"Temp/EditClaims/<owner>.claim\\\"\"}"));
            Assert.That(Directory.Exists(Path.Combine(m_Project, "Temp", "EditClaims", "Sessions")), Is.False);
        }

        [Test]
        public void GuardAnswersAntigravityWithADenyDecision()
        {
            string call = $"{{\"conversationId\":\"a1\",\"cwd\":{Json(m_Project)},\"toolCall\":{{\"name\":\"write_file\",\"args\":{{\"Path\":\"Assets/Art/x.png\"}}}}}}";
            var result = Guard("hook", call);
            Assert.That(result.ExitCode, Is.EqualTo(0));
            Assert.That(result.Output, Does.Contain("\"decision\":\"deny\""));
        }

        [Test]
        public void GuardLetsEverythingThroughWhenItCantReadTheCall() =>
            Assert.That(Guard("hook", "this isn't json").ExitCode, Is.EqualTo(0));

        [Test]
        public void CheckSaysWhichPathsAreClaimed()
        {
            Assert.That(Guard("check -Owner Me -Paths Assets/Other.cs").ExitCode, Is.EqualTo(0));
            var claimed = Guard("check -Owner Me -Paths Assets/Art/a.png");
            Assert.That(claimed.ExitCode, Is.EqualTo(3));
            Assert.That(claimed.Output, Does.StartWith("claimed"));
            Assert.That(Guard("check -Owner Physics -Paths Assets/Art/a.png").ExitCode, Is.EqualTo(0), "Your own claim never blocks you.");
        }

        [Test]
        public void MessageSentFromAShellReachesTheEditor()
        {
            var result = Recovery("send -Owner \"Camera rig\" -To \"Save system\" -Text \"Done with CameraController.cs\"");
            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            var received = AgentMessages.ReadNew("Save system");
            Assert.That(received, Has.Count.EqualTo(1));
            Assert.That(received[0].From, Is.EqualTo("Camera rig"));
            Assert.That(received[0].Text, Is.EqualTo("Done with CameraController.cs"));
        }

        [Test]
        public void MessageSentFromTheEditorIsReadOnceFromAShell()
        {
            AgentMessages.Send("Save system", AgentMessages.Everyone, "Refreshing now.");
            var first = Recovery("inbox -Owner \"Camera rig\"");
            Assert.That(first.ExitCode, Is.EqualTo(0));
            Assert.That(first.Output, Does.Contain("Save system (to everyone): Refreshing now."));
            Assert.That(Recovery("inbox -Owner \"Camera rig\"").ExitCode, Is.EqualTo(1), "Read already.");
            Assert.That(AgentMessages.PeekNew("Camera rig"), Is.Empty, "The Editor sees it read too.");
        }

        [Test]
        public void RelaunchKeepsTheSceneBackupsAndSkipsThePrompts()
        {
            string root = Path.Combine(m_Project, "Logs", "AgentCoordination");
            string crash = Path.Combine(root, "Crashes", "2026-01-01_000000");
            string backups = Path.Combine(m_Project, "Temp", "__Backupscenes");
            Directory.CreateDirectory(crash);
            Directory.CreateDirectory(backups);
            Directory.CreateDirectory(Path.Combine(root, "Recovery"));
            File.WriteAllText(Path.Combine(backups, "0.backup"), "scene");
            string now = DateTime.UtcNow.ToString("o");
            File.WriteAllText(Path.Combine(root, "Recovery", "claim.json"), $"{{\"Owner\":\"Me\",\"ClaimedUtc\":\"{now}\",\"TouchedUtc\":\"{now}\"}}");
            // A program that writes down what it was started with stands in for the Editor.
            string started = Path.Combine(m_Project, "started.txt");
            File.WriteAllText(Path.Combine(m_Project, "editor.cmd"), $"@echo %* > \"{started}\"\r\n");
            File.WriteAllText(Path.Combine(root, "Editor.json"),
                $"{{\"ProcessId\":0,\"QuitCleanly\":false,\"ProjectPath\":{Json(m_Project)},\"ExecutablePath\":{Json(Path.Combine(m_Project, "editor.cmd"))},\"Arguments\":[]}}");

            var result = Recovery("relaunch -Owner Me");
            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output + result.Error);
            Assert.That(Directory.Exists(backups), Is.False);
            Assert.That(File.ReadAllText(Path.Combine(crash, "scene-backup", "0.backup")), Is.EqualTo("scene"));
            Assert.That(result.Output, Does.Contain("scene-backup"));
            Assert.That(() => File.Exists(started) ? File.ReadAllText(started) : string.Empty,
                Does.Contain("-ignoreCompilerErrors").After(5000, 100));
        }

        // ---- running the scripts ------------------------------------------------------------------------------------

        struct Result
        {
            public int ExitCode;
            public string Output;
            public string Error;
        }

        static string ScriptFolder => Path.GetFullPath(Path.Combine(PlayModeLock.PackageFolder, "Recovery~"));

        Result Guard(string arguments, string input = null) =>
            Run(Path.Combine(ScriptFolder, EditGuard.ScriptName), $"{arguments} -Project \"{m_Project}\"", input);

        Result Recovery(string arguments) =>
            Run(Path.Combine(ScriptFolder, "unity-recovery.ps1"), $"{arguments} -Project \"{m_Project}\"", null);

        Result Run(string script, string arguments, string input)
        {
            var start = new ProcessStartInfo("powershell", $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" {arguments}")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = m_Project
            };
            using var process = Process.Start(start);
            if (input != null)
                process.StandardInput.Write(input);
            process.StandardInput.Close();
            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(30000))
            {
                process.Kill();
                Assert.Fail("The script didn't finish in 30 s.");
            }
            return new Result { ExitCode = process.ExitCode, Output = output.Trim(), Error = error.Trim() };
        }

        string Call(string session, string tool, string toolInput) =>
            $"{{\"session_id\":\"{session}\",\"cwd\":{Json(m_Project)},\"tool_name\":\"{tool}\",\"tool_input\":{toolInput}}}";

        static string Json(string text) =>
            "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
    }
}
