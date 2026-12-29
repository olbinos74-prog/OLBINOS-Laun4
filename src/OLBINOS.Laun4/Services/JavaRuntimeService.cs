using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OLBINOS.Laun4.Services
{
    public sealed class JavaRuntimeInfo
    {
        public string ExecutablePath { get; init; } = "";
        public string Version { get; init; } = "Unknown";
        public bool Is64Bit { get; init; } = true;
        public string DisplayName =>
            $"Java {Version} ({(Is64Bit ? "64-bit" : "32-bit")}) — {ExecutablePath}";
    }

    public sealed class JavaRuntimeSettings
    {
        public bool AutoDetectJava { get; set; }
        public string JavaPath { get; set; } = "";
        public int MinimumRamMb { get; set; } = 1024;
        public int MaximumRamMb { get; set; } = 4096;
        public string ExtraJvmArguments { get; set; } = "";
    }

    public static class JavaRuntimeService
    {
        private static string SettingsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "OLBINOS-Laun4", "java-settings.json");

        public static JavaRuntimeSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var settings = JsonSerializer.Deserialize<JavaRuntimeSettings>(
                        File.ReadAllText(SettingsPath));
                    if (settings != null && settings.MinimumRamMb >= 512 &&
                        settings.MaximumRamMb >= settings.MinimumRamMb)
                    {
                        // Older settings files did not contain AutoDetectJava.
                        if (string.IsNullOrWhiteSpace(settings.JavaPath))
                            settings.AutoDetectJava = true;
                        return settings;
                    }
                }
            }
            catch
            {
                // A damaged settings file falls back to safe defaults.
            }

            return new JavaRuntimeSettings
            {
                AutoDetectJava = true,
                MinimumRamMb = 1024,
                MaximumRamMb = Math.Min(4096, GetSafeMemoryLimitMb())
            };
        }

        public static void Save(JavaRuntimeSettings settings)
        {
            string directory = Path.GetDirectoryName(SettingsPath)!;
            Directory.CreateDirectory(directory);
            string temporaryPath = SettingsPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings,
                new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, SettingsPath, true);
        }

        public static int GetSafeMemoryLimitMb()
        {
            long availableBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            if (availableBytes <= 0)
                availableBytes = 8L * 1024 * 1024 * 1024;
            int availableMb = (int)Math.Min(int.MaxValue,
                availableBytes / (1024 * 1024));
            return Math.Max(1024, (int)(availableMb * 0.85));
        }

        public static Task<List<JavaRuntimeInfo>> DiscoverAsync() =>
            Task.Run(Discover);

        private static List<JavaRuntimeInfo> Discover()
        {
            var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddJavaCandidate(candidates, Environment.GetEnvironmentVariable("JAVA_HOME"));
            foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "")
                         .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                AddJavaCandidate(candidates, entry);

            string programFiles = Environment.GetFolderPath(
                Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(
                Environment.SpecialFolder.ProgramFilesX86);
            string localPrograms = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs");
            string appData = Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData);

            foreach (string root in new[]
            {
                Path.Combine(programFiles, "Java"),
                Path.Combine(programFiles, "Eclipse Adoptium"),
                Path.Combine(programFiles, "Microsoft"),
                Path.Combine(programFiles, "Zulu"),
                Path.Combine(programFilesX86, "Java"),
                Path.Combine(localPrograms, "Eclipse Adoptium"),
                Path.Combine(localPrograms, "Microsoft"),
                Path.Combine(appData, ".minecraft", "runtime"),
                Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.UserProfile), ".jdks")
            })
                SearchRoot(root, candidates, 5);

            var results = new List<JavaRuntimeInfo>();
            foreach (string candidate in candidates)
            {
                JavaRuntimeInfo? runtime = Inspect(candidate);
                if (runtime != null)
                    results.Add(runtime);
            }

            return results.OrderByDescending(item => ParseMajor(item.Version))
                .ThenBy(item => item.ExecutablePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static Task<JavaRuntimeInfo?> ValidateAsync(string path) =>
            Task.Run(() =>
            {
                string fullPath;
                try { fullPath = Path.GetFullPath(path); }
                catch { return null; }
                return Inspect(fullPath);
            });

        private static void AddJavaCandidate(HashSet<string> candidates, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            string path = value.Trim().Trim('"');
            if (File.Exists(path) &&
                (Path.GetFileName(path).Equals("javaw.exe", StringComparison.OrdinalIgnoreCase) ||
                 Path.GetFileName(path).Equals("java.exe", StringComparison.OrdinalIgnoreCase)))
            {
                candidates.Add(Path.GetFullPath(path));
                return;
            }

            foreach (string executable in new[] { "javaw.exe", "java.exe" })
            {
                string directCandidate = Path.Combine(path, executable);
                if (File.Exists(directCandidate))
                    candidates.Add(Path.GetFullPath(directCandidate));

                string binCandidate = Path.Combine(path, "bin", executable);
                if (File.Exists(binCandidate))
                    candidates.Add(Path.GetFullPath(binCandidate));
            }
        }

        private static void SearchRoot(string root, HashSet<string> candidates, int depth)
        {
            if (depth < 0 || !Directory.Exists(root))
                return;
            AddJavaCandidate(candidates, root);
            try
            {
                foreach (string file in Directory.EnumerateFiles(root, "javaw.exe",
                             SearchOption.TopDirectoryOnly))
                    candidates.Add(Path.GetFullPath(file));
                foreach (string file in Directory.EnumerateFiles(root, "java.exe",
                             SearchOption.TopDirectoryOnly))
                    candidates.Add(Path.GetFullPath(file));
                foreach (string directory in Directory.EnumerateDirectories(root))
                    SearchRoot(directory, candidates, depth - 1);
            }
            catch
            {
                // Ignore inaccessible runtime folders and continue scanning.
            }
        }

        private static JavaRuntimeInfo? Inspect(string executablePath)
        {
            if (!File.Exists(executablePath))
                return null;
            string fileName = Path.GetFileName(executablePath);
            if (!fileName.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase) &&
                !fileName.Equals("java.exe", StringComparison.OrdinalIgnoreCase))
                return null;

            string consolePath = fileName.Equals("javaw.exe",
                StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(Path.GetDirectoryName(executablePath)!, "java.exe")
                : executablePath;
            if (!File.Exists(consolePath))
                return null;

            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = consolePath,
                        Arguments = "-XshowSettings:properties -version",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    }
                };
                process.Start();
                string output = process.StandardOutput.ReadToEnd() +
                    Environment.NewLine + process.StandardError.ReadToEnd();
                if (!process.WaitForExit(5000))
                {
                    process.Kill(true);
                    return null;
                }

                Match versionMatch = Regex.Match(output,
                    @"(?:version\s+""(?<v>[^""]+)""|openjdk\s+(?<v>\S+))",
                    RegexOptions.IgnoreCase);
                if (!versionMatch.Success)
                    return null;

                Match architectureMatch = Regex.Match(output,
                    @"sun\.arch\.data\.model\s*=\s*(?<bits>32|64)",
                    RegexOptions.IgnoreCase);
                bool is64Bit = !architectureMatch.Success ||
                    architectureMatch.Groups["bits"].Value == "64";

                return new JavaRuntimeInfo
                {
                    ExecutablePath = Path.GetFullPath(executablePath),
                    Version = versionMatch.Groups["v"].Value,
                    Is64Bit = is64Bit
                };
            }
            catch
            {
                return null;
            }
        }

        private static int ParseMajor(string version)
        {
            Match match = Regex.Match(version, @"^(?:1\.)?(?<major>\d+)");
            return match.Success && int.TryParse(match.Groups["major"].Value,
                out int major) ? major : 0;
        }
    }
}
