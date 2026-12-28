using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Kiwindow.Engine;
using Kiwindow.Ui;

namespace Kiwindow.Tests
{
    /// <summary>Console test runner: prints one line per test and "N passed, M failed"; exit code = failures.</summary>
    internal static class Program
    {
        static int _passed, _failed;

        [STAThread]
        static int Main()
        {
            // Before anything reads Paths: the tests never see the real profiles.
            var home = Path.Combine(Path.GetTempPath(), "kiwindow-tests-" + Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable("KIWINDOW_HOME", home);
            Directory.CreateDirectory(home);

            Run("every string exists in both languages", StringsParity);
            Run("profile round-trips through JSON", ProfileRoundTrip);
            Run("legacy captures with {} lists still load", LegacyEmptyLists);
            Run("default names skip taken ones", DefaultNames);
            Run("each enumeration looks programs up again", ProgramsAreLookedUpAgain);
            Run("saving again replaces the file, drops the full command line and leaves nothing behind", SaveReplaces);
            Run("a profile left by an interrupted save comes back", InterruptedSave);
            Run("a deleted profile stays deleted", DeletedStaysDeleted);
            Run("one restore at a time", OneRestoreAtATime);
            Run("a cancelled restore does nothing and frees the way", CancelledRestore);
            Run("only local drives are read to show a profile", LocalPaths);
            Run("module builds its page and tray menu like the host", ModuleSmoke.Run);
            Directory.Delete(home, true);
            Console.WriteLine($"{_passed} passed, {_failed} failed");
            return _failed;
        }

        static void Run(string name, Action test)
        {
            try { test(); _passed++; Console.WriteLine("ok    " + name); }
            catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + ": " + ex.Message); }
        }

        static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

        static void StringsParity()
        {
            var en = Strings.EnglishTable.Keys.ToList();
            var pt = Strings.PortugueseTable.Keys.ToList();
            var missing = en.Except(pt).Concat(pt.Except(en)).ToList();
            Check(missing.Count == 0, "missing: " + string.Join(", ", missing));
        }

        static string TempFile(string json)
        {
            var dir = Path.Combine(Path.GetTempPath(), "kiwindow-tests");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "Test_2026-01-02_03-04-05.json");
            File.WriteAllText(path, json);
            return path;
        }

        static void ProfileRoundTrip()
        {
            var path = TempFile(@"{ ""CapturadoEm"": ""2026-01-02T03:04:05"", ""Monitores"": [ { ""Dispositivo"": ""DISPLAY1"", ""Principal"": true, ""X"": 0, ""Y"": 0, ""Largura"": 1920, ""Altura"": 1080 } ],
                ""Janelas"": [ { ""OrdemZ"": 1, ""Titulo"": ""B"", ""Processo"": ""b.exe"", ""X"": 10, ""Y"": 20, ""Largura"": 300, ""Altura"": 200, ""Arquivos"": [], ""PastasExplorer"": [] },
                               { ""OrdemZ"": 0, ""Titulo"": ""A"", ""Processo"": ""a.exe"", ""Maximizada"": true, ""Arquivos"": [""C:/x.txt""], ""PastasExplorer"": [] } ] }");
            var p = ProfileStore.Load(path);
            Check(p.Nome == "Test", "name from file: " + p.Nome);
            Check(p.Janelas.Select(j => j.Titulo).SequenceEqual(new[] { "A", "B" }), "z-order");
            Check(p.Janelas[0].Maximizada && p.Janelas[1].Largura == 300, "fields");
            Check(p.Monitores.Count == 1 && p.Monitores[0].Work.W == 1920, "work area falls back to bounds");
        }

        static void LegacyEmptyLists()
        {
            var path = TempFile(@"{ ""Janelas"": [ { ""Titulo"": ""A"", ""Processo"": ""a.exe"", ""Arquivos"": {}, ""PastasExplorer"": {} } ] }");
            var p = ProfileStore.Load(path);
            Check(p.Janelas[0].Arquivos.Count == 0 && p.Janelas[0].Pasta == null, "{} must read as an empty list");
        }

        static void ProgramsAreLookedUpAgain()
        {
            const uint reused = uint.MaxValue;   // no real process has this id
            WindowList.CacheExe[reused] = @"C:\old.exe";
            WindowList.Visible(true);
            Check(!WindowList.CacheExe.ContainsKey(reused), "a path from an earlier enumeration was kept");
        }

        const string Saved = @"{ ""Computador"": ""PC"", ""Janelas"": [ { ""Titulo"": ""A"", ""Processo"": ""a.exe"", ""Executavel"": ""C:\\a.exe"",
            ""LinhaComando"": ""C:\\a.exe --one C:\\x.txt"", ""Argumentos"": ""--one C:\\x.txt"", ""Arquivos"": [""C:\\x.txt""], ""PastasExplorer"": [""\\\\server\\share""] } ] }";

        static string ProfilePath(string name)
        {
            Directory.CreateDirectory(ProfileStore.Pasta);
            foreach (var f in Directory.GetFiles(ProfileStore.Pasta)) File.Delete(f);
            return Path.Combine(ProfileStore.Pasta, name + "_2026-01-02_03-04-05.json");
        }

        static void SaveReplaces()
        {
            var path = ProfilePath("Work");
            File.WriteAllText(path, Saved);
            ProfileStore.Save(ProfileStore.Load(path));
            Check(Directory.GetFiles(ProfileStore.Pasta).SequenceEqual(new[] { path }), "only the profile stays in the folder");
            Check(!File.ReadAllText(path).Contains("LinhaComando"), "full command line kept");
            var w = ProfileStore.Load(path).Janelas.Single();
            Check(w.Executavel == @"C:\a.exe" && w.Argumentos == @"--one C:\x.txt" && w.Arquivos.Single() == @"C:\x.txt" && w.Pasta == @"\\server\share",
                  "everything a restore uses must survive");
        }

        static void InterruptedSave()
        {
            void Leftover(string path, string json)
            {
                File.WriteAllText(path, json);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
            }
            var newer = Saved.Replace(@"""A""", @"""B""");

            var target = ProfilePath("Work");
            Leftover(target + ".tmp", newer);
            Leftover(target + ".bak", Saved);
            Check(ProfileStore.LoadAll().Single().Janelas[0].Titulo == "B", "a complete new file wins");
            Check(File.Exists(target), "back in place");

            target = ProfilePath("Work");
            Leftover(target + ".tmp", newer.Substring(0, 60));
            Leftover(target + ".bak", Saved);
            Check(ProfileStore.LoadAll().Single().Janelas[0].Titulo == "A", "a partial new file loses to the backup");

            target = ProfilePath("Work");
            Leftover(target, Saved);
            Leftover(target + ".tmp", newer);
            Check(ProfileStore.LoadAll().Single().Janelas[0].Titulo == "A", "an existing profile is never overwritten");

            target = ProfilePath("Work");
            File.WriteAllText(target + ".tmp", newer);
            Check(ProfileStore.LoadAll().Count == 0 && File.Exists(target + ".tmp"), "a save in progress is left alone");
        }

        static void DeletedStaysDeleted()
        {
            var path = ProfilePath("Work");
            File.WriteAllText(path, Saved);
            File.WriteAllText(path + ".bak", Saved);
            ProfileStore.Delete(ProfileStore.Load(path));
            Check(ProfileStore.LoadAll().Count == 0, "came back from its backup");
        }

        static void OneRestoreAtATime()
        {
            using (var release = new ManualResetEvent(false))
            {
                var first = Restorer.RunExclusive(() => { release.WaitOne(10000); return new RestoreResult(); });
                Check(Restorer.IsRunning, "running");
                bool ran = false;
                var second = Restorer.RunExclusive(() => { ran = true; return new RestoreResult(); });
                Check(second.Wait(5000) && second.Result == null && !ran, "the second one must not start");
                release.Set();
                Check(first.Wait(5000) && first.Result != null && !Restorer.IsRunning, "free again");
            }
        }

        static void CancelledRestore()
        {
            // Cancelled from the start, so no window of this PC is touched.
            var task = Restorer.RunAsync(new Profile(), new CancellationToken(true));
            try { task.Wait(5000); } catch (AggregateException) { }
            Check(task.IsCanceled && !Restorer.IsRunning, "cancelled: " + task.Status);
        }

        static void LocalPaths()
        {
            foreach (var path in new[] { @"C:\a\b.exe", "d:/a.exe" }) Check(KiwindowView.IsLocalPath(path), path);
            foreach (var path in new[] { @"\\server\share\a.exe", "//server/share/a.exe", @"\\?\UNC\server\share\a.exe", @"\??\UNC\server\a.exe", @" \\server\a.exe", "a.exe", "C:a.exe", "" })
                Check(!KiwindowView.IsLocalPath(path), path);
        }

        static void DefaultNames()
        {
            Strings.SetLanguage("en");
            Check(KiwindowView.DefaultName(new List<string>()) == "Layout 1", "first");
            Check(KiwindowView.DefaultName(new[] { "Layout 2", "Work" }) == "Layout 3", "skips to a free number");
            Check(KiwindowView.DefaultName(new[] { "Layout 3", "x" }) == "Layout 4", "taken 3");
        }
    }
}
