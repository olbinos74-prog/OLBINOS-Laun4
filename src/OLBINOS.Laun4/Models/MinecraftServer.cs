namespace OLBINOS.Laun4.Models
{
    /// <summary>
    /// A locally saved multiplayer server entry.
    /// </summary>
    public sealed class MinecraftServer
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string Address { get; set; } = "";
        public int Port { get; set; } = 25565;
    }
}
