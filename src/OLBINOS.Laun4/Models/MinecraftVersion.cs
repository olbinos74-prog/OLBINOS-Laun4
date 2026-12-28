namespace OLBINOS.Laun4.Models
{
    /// <summary>
    /// Metadata and download information for a Minecraft version.
    /// </summary>
    public sealed class MinecraftVersion
    {
        public string Id { get; set; } = "";
        public string Type { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string JsonUrl { get; set; } = "";
        public string Json { get; set; } = "";
        public string MainClass { get; set; } = "";
        public int? JavaMajorVersion { get; set; }
        public int LibraryCount { get; set; }
        public string ClientDownloadUrl { get; set; } = "";
        public string ClientSha1 { get; set; } = "";
        public long? ClientSize { get; set; }
    }
}
