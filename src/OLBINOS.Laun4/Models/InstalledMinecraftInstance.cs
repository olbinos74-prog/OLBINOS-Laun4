namespace OLBINOS.Laun4.Models
{
    /// <summary>
    /// Describes one isolated Minecraft installation owned by OLBINOS.
    /// </summary>
    public sealed class InstalledMinecraftInstance
    {
        public string Id { get; set; } = "";
        public string Directory { get; set; } = "";
        public string Name { get; set; } = "";
        public string MinecraftVersion { get; set; } = "";
        public string Loader { get; set; } = "";
        public string LoaderVersion { get; set; } = "";
        public string LaunchVersion { get; set; } = "";
        public string GameDirectory { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string IconPath { get; set; } = "";
    }
}
