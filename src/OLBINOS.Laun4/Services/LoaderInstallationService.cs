using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using CmlLib.Core;
using CmlLib.Core.Installer.Forge;
using CmlLib.Core.Installer.NeoForge;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.ModLoaders.QuiltMC;

namespace OLBINOS.Laun4.Services
{
    public static class LoaderInstallationService
    {
        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };

        public static async Task<string> UpdateAsync(
            string gameDirectory,
            string minecraftVersion,
            string currentLoader,
            LoaderOption targetLoader)
        {
            if (string.IsNullOrWhiteSpace(gameDirectory))
                throw new ArgumentException("Game directory is required.", nameof(gameDirectory));

            if (string.IsNullOrWhiteSpace(minecraftVersion))
                throw new ArgumentException("Minecraft version is required.", nameof(minecraftVersion));

            if (string.IsNullOrWhiteSpace(currentLoader))
                throw new ArgumentException("Current loader is required.", nameof(currentLoader));

            if (targetLoader == null)
                throw new ArgumentNullException(nameof(targetLoader));

            if (!string.Equals(
                currentLoader,
                targetLoader.Engine,
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Updating an instance cannot change its loader type.");
            }

            if (string.IsNullOrWhiteSpace(targetLoader.Version))
                throw new ArgumentException(
                    "A target loader version is required.",
                    nameof(targetLoader));

            // Reuse the established installer. It adds the selected loader
            // profile and its runtime dependencies to this instance's game directory.
            return await InstallAsync(gameDirectory, minecraftVersion, targetLoader);
        }

        public static async Task<string> ChangeAsync(
            string gameDirectory,
            string minecraftVersion,
            string currentLoader,
            LoaderOption targetLoader)
        {
            if (string.IsNullOrWhiteSpace(gameDirectory))
                throw new ArgumentException("Game directory is required.", nameof(gameDirectory));

            if (string.IsNullOrWhiteSpace(minecraftVersion))
                throw new ArgumentException("Minecraft version is required.", nameof(minecraftVersion));

            if (string.IsNullOrWhiteSpace(currentLoader))
                throw new ArgumentException("Current loader is required.", nameof(currentLoader));

            if (targetLoader == null)
                throw new ArgumentNullException(nameof(targetLoader));

            string[] supportedEngines = { "Vanilla", "Forge", "NeoForge", "Fabric", "Quilt" };
            if (!supportedEngines.Contains(targetLoader.Engine, StringComparer.OrdinalIgnoreCase))
                throw new NotSupportedException("Unsupported Minecraft loader: " + targetLoader.Engine);

            bool isVanilla = string.Equals(
                targetLoader.Engine, "Vanilla", StringComparison.OrdinalIgnoreCase);

            if (!isVanilla && string.IsNullOrWhiteSpace(targetLoader.Version))
                throw new ArgumentException(
                    "A target loader version is required.", nameof(targetLoader));

            // Install the new version profile into the same isolated game directory.
            // No mods, configs, shaderpacks, saves or other user data are removed.
            return await InstallAsync(gameDirectory, minecraftVersion, targetLoader);
        }

        public static async Task<string> InstallAsync(
            string gameDirectory,
            string minecraftVersion,
            LoaderOption loader)
        {
            if (loader == null)
                throw new ArgumentNullException(nameof(loader));

            var path = new MinecraftPath(gameDirectory);
            var launcher = new MinecraftLauncher(path);
            string installedVersion;

            switch (loader.Engine)
            {
                case "Vanilla":
                    installedVersion = minecraftVersion;
                    break;

                case "Forge":
                    installedVersion = await new ForgeInstaller(launcher)
                        .Install(minecraftVersion, loader.Version, new ForgeInstallOptions());
                    break;

                case "NeoForge":
                    installedVersion = await new NeoForgeInstaller(launcher)
                        .Install(minecraftVersion, loader.Version, new ForgeInstallOptions());
                    break;

                case "Fabric":
                    installedVersion = await new FabricInstaller(Http)
                        .Install(minecraftVersion, loader.Version, path);
                    break;

                case "Quilt":
                    installedVersion = await new QuiltInstaller(Http)
                        .Install(minecraftVersion, loader.Version, path);
                    break;

                default:
                    throw new NotSupportedException(
                        "Unsupported Minecraft loader: " + loader.Engine);
            }

            // Loader installers create the profile first. CmlLib then downloads
            // all remaining libraries, assets and the matching Java runtime.
            await launcher.InstallAsync(installedVersion);
            return installedVersion;
        }
    }
}