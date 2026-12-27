using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace OLBINOS.Laun4.Services
{
    /// <summary>
    /// Checks loader support against each loader's public version catalog.
    /// A null result means the catalog could not be verified; it is not treated
    /// as proof that a loader is incompatible.
    /// </summary>
    public static class LoaderCompatibilityService
    {
        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        public static async Task<Dictionary<string, bool>?> CheckAsync(
            string minecraftVersion)
        {
            try
            {
                var results = await Task.WhenAll(
                    CheckForgeAsync(minecraftVersion),
                    CheckNeoForgeAsync(minecraftVersion),
                    CheckFabricAsync(minecraftVersion),
                    CheckQuiltAsync(minecraftVersion));

                return new Dictionary<string, bool>
                {
                    ["Forge"] = results[0],
                    ["NeoForge"] = results[1],
                    ["Fabric"] = results[2],
                    ["Quilt"] = results[3]
                };
            }
            catch
            {
                // Keep choices available when an upstream catalog is offline.
                return null;
            }
        }

        private static async Task<bool> CheckForgeAsync(string mcVersion)
        {
            string json = await Http.GetStringAsync(
                "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json");

            using JsonDocument document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty(
                "promos", out JsonElement promos) ||
                promos.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Forge catalog format changed.");

            return promos.EnumerateObject().Any(p =>
                p.Name.StartsWith(mcVersion + "-", StringComparison.Ordinal));
        }

        private static async Task<bool> CheckNeoForgeAsync(string mcVersion)
        {
            // NeoForge 1.20.1 is published under the legacy "forge" Maven
            // artifact, while 1.20.2+ uses the "neoforge" artifact.
            string artifact = mcVersion == "1.20.1" ? "forge" : "neoforge";
            string xml = await Http.GetStringAsync(
                $"https://maven.neoforged.net/releases/net/neoforged/{artifact}/maven-metadata.xml");

            XDocument document = XDocument.Parse(xml);
            string prefix = GetNeoForgeVersionPrefix(mcVersion);
            if (string.IsNullOrEmpty(prefix))
                return false;

            return document.Descendants("version").Any(element =>
                (element.Value ?? "").StartsWith(
                    prefix, StringComparison.Ordinal));
        }

        private static string GetNeoForgeVersionPrefix(string mcVersion)
        {
            string[] parts = mcVersion.Split('.');
            if (parts.Length < 3 ||
                !int.TryParse(parts[0], out int major) ||
                !int.TryParse(parts[1], out int minor))
                return "";

            // NeoForge's version line follows MC 1.20.2+ as 20.x / 21.x.
            // 1.20.1 uses the legacy 47.1 line.
            if (major == 1 && minor == 20)
            {
                if (int.TryParse(parts[2], out int patch) && patch == 1)
                    return "47.1.";
                return "20." + (parts.Length > 2 ? parts[2] : "") + ".";
            }

            if (major == 1 && minor >= 21 &&
                int.TryParse(parts[2], out int neoForgePatch))
                return "21." + neoForgePatch + ".";

            return "";
        }

        private static async Task<bool> CheckFabricAsync(string mcVersion)
        {
            string json = await Http.GetStringAsync(
                "https://meta.fabricmc.net/v2/versions/game");

            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Array &&
                document.RootElement.EnumerateArray().Any(item =>
                    item.TryGetProperty("version", out JsonElement version) &&
                    version.GetString() == mcVersion);
        }

        private static async Task<bool> CheckQuiltAsync(string mcVersion)
        {
            string json = await Http.GetStringAsync(
                "https://meta.quiltmc.org/v3/versions/game");

            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Array &&
                document.RootElement.EnumerateArray().Any(item =>
                    item.TryGetProperty("version", out JsonElement version) &&
                    version.GetString() == mcVersion);
        }
    }
}
