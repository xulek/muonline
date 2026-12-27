using Client.Data.Texture;
using Microsoft.Xna.Framework.Graphics;

namespace Client.Main.Content
{
    public class ClientTexture
    {
        // The CPU and GPU tasks belong to the same cache entry and expire with it.
        internal Task<TextureData> LoadTask;
        internal Task UploadTask;
        internal bool Remastered;
        internal long RetryAfterMs;

        private volatile TextureData _info;
        public TextureData Info { get => _info; set => _info = value; }
        // Temporary upload data; retain only the compact source after GPU creation.
        internal byte[] PreparedRgba;
        public TextureScript Script { get; set; }
        private volatile Texture2D _texture;
        public Texture2D Texture { get => _texture; set => _texture = value; }
        public DateTime LastAccessUtc { get; set; } = DateTime.UtcNow;
        public int LastAccessFrame;
    }
}
