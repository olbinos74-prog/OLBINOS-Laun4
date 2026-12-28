using System;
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

            if (!string.Equals(loader.Engine, "Vanilla", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(installedVersion, minecraftVersion, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    loader.Engine + " installer returned a Vanilla profile instead of a loader profile.");
            }

            // Loader installers create the profile first. CmlLib then downloads
            // all remaining libraries, assets and the matching Java runtime.
            await launcher.InstallAsync(installedVersion);
            return installedVersion;
        }
    }
}