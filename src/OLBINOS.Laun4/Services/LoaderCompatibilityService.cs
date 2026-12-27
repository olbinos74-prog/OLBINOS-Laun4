using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace OLBINOS.Laun4.Services
{
    public sealed class LoaderOption
    {
        public string Engine { get; init; } = "";
        public string Version { get; init; } = "";
        public string DisplayName { get; init; } = "";
    }

    public static class LoaderCompatibilityService
    {
        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        public static async Task<List<LoaderOption>> GetOptionsAsync(string minecraftVersion)
        {
            var options = new List<LoaderOption>
            {
                new LoaderOption { Engine = "Vanilla", Version = "", DisplayName = "Vanilla" }
            };

            var providers = new Func<Task<List<LoaderOption>>>[]
            {
                () => GetForgeVersionsAsync(minecraftVersion),
                () => GetNeoForgeVersionsAsync(minecraftVersion),
                () => GetFabricVersionsAsync(minecraftVersion),
                () => GetQuiltVersionsAsync(minecraftVersion)
            };

            // A temporary outage of one provider must not hide loaders from
            // the other providers.
            foreach (var provider in providers)
            {
                try
                {
                    options.AddRange(await provider());
                }
                catch
                {
                    // Keep the successfully retrieved options.
                }
            }

            return options;
        }

        private static async Task<List<LoaderOption>> GetForgeVersionsAsync(string mc)
        {
            string json = await Http.GetStringAsync("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json");
            using var doc = JsonDocument.Parse(json);
            var result = new List<LoaderOption>();
            if (!doc.RootElement.TryGetProperty("promos", out var promos)) return result;

            foreach (var item in promos.EnumerateObject())
            {
                if (!item.Name.StartsWith(mc + "-", StringComparison.Ordinal) ||
                    item.Value.ValueKind != JsonValueKind.String)
                    continue;

                string forgeVersion = item.Value.GetString() ?? "";
                if (string.IsNullOrWhiteSpace(forgeVersion))
                    continue;

                result.Add(new LoaderOption
                {
                    Engine = "Forge",
                    Version = forgeVersion,
                    DisplayName = "Forge — " + forgeVersion
                });
            }
            return result.GroupBy(x => x.Version).Select(g => g.First())
                .OrderByDescending(x => x.Version, StringComparer.Ordinal).ToList();
        }

        private static async Task<List<LoaderOption>> GetNeoForgeVersionsAsync(string mc)
        {
            if (mc == "1.20.1")
                return new List<LoaderOption>();

            const string artifact = "neoforge";
            string xml = await Http.GetStringAsync($"https://maven.neoforged.net/releases/net/neoforged/{artifact}/maven-metadata.xml");
            var doc = XDocument.Parse(xml);
            string prefix = GetNeoForgePrefix(mc);
            if (string.IsNullOrEmpty(prefix)) return new();
            return doc.Descendants("version").Select(x => x.Value)
                .Where(v => v.StartsWith(prefix, StringComparison.Ordinal))
                .Distinct().OrderByDescending(v => v, StringComparer.Ordinal)
                .Select(v => new LoaderOption { Engine = "NeoForge", Version = v, DisplayName = "NeoForge — " + v }).ToList();
        }

        private static string GetNeoForgePrefix(string mc)
        {
            string[] p = mc.Split('.');
            if (p.Length < 3 || !int.TryParse(p[0], out int major) ||
                !int.TryParse(p[1], out int minor) || !int.TryParse(p[2], out int patch) || major != 1)
                return "";
            if (minor == 20 && patch == 1) return "";
            if (minor == 20) return "20." + patch + ".";
            if (minor >= 21) return "21." + patch + ".";
            return "";
        }

        private static async Task<List<LoaderOption>> GetFabricVersionsAsync(string mc)
        {
            string json = await Http.GetStringAsync($"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(mc)}");
            using var doc = JsonDocument.Parse(json);
            var versions = new List<string>();
            foreach (var item in doc.RootElement.EnumerateArray())
                if (item.TryGetProperty("loader", out var loader) &&
                    loader.TryGetProperty("version", out var version) &&
                    version.ValueKind == JsonValueKind.String)
                    versions.Add(version.GetString()!);
            return versions.Distinct().Select(v => new LoaderOption { Engine = "Fabric", Version = v, DisplayName = "Fabric — " + v }).ToList();
        }

        private static async Task<List<LoaderOption>> GetQuiltVersionsAsync(string mc)
        {
            string json = await Http.GetStringAsync($"https://meta.quiltmc.org/v3/versions/loader/{Uri.EscapeDataString(mc)}");
            using var doc = JsonDocument.Parse(json);
            var versions = new List<string>();
            foreach (var item in doc.RootElement.EnumerateArray())
                if (item.TryGetProperty("loader", out var loader) &&
                    loader.TryGetProperty("version", out var version) &&
                    version.ValueKind == JsonValueKind.String)
                    versions.Add(version.GetString()!);
            return versions.Distinct().Select(v => new LoaderOption { Engine = "Quilt", Version = v, DisplayName = "Quilt — " + v }).ToList();
        }
    }
}