using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Client.Data.Texture
{
    public class OZJReader : BaseReader<TextureData>
    {
        public const int MAX_WIDTH = 1024;
        public const int MAX_HEIGHT = 1024;

        protected override TextureData Read(byte[] buffer)
        {
            // OZJ repeats the first 24 JPEG bytes. Keep the decoded row order.
            var jpgBuffer = buffer.AsSpan(24);

            using var image = Image.Load<Rgb24>(jpgBuffer);
            int jpegWidth = image.Width;
            int jpegHeight = image.Height;

            if (jpegWidth > MAX_WIDTH || jpegHeight > MAX_HEIGHT)
            {
                throw new FileLoadException($"Invalid OZJ Dimensions: Width={jpegWidth}, Height={jpegHeight}");
            }

            // Copiar dados de imagem
            var data = new byte[jpegWidth * jpegHeight * 3];
            image.CopyPixelDataTo(data);

            return new TextureData
            {
                Width = jpegWidth,
                Height = jpegHeight,
                Components = 3,
                Data = data,
                IsCompressed = false,
                Format = TextureSurfaceFormat.Color
            };
        }
    }
}