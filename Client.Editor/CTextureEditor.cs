using BCnEncoder.Decoder;
using Client.Data.OZB;
using Client.Data.Texture;
using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using CompressionFormat = BCnEncoder.Shared.CompressionFormat;

namespace Client.Editor
{
    public partial class CTextureEditor : UserControl
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public TextureData? Data { get; private set; }

        public CTextureEditor()
        {
            InitializeComponent();
            pictureBox1.BackColor = Color.White;
            pictureBox1.Disposed += (_, _) => pictureBox1.Image?.Dispose();
        }

        public async Task InitAsync(string filePath)
        {
            // Readers also decode the file synchronously after the asynchronous read.
            var texture = await Task.Run(() => ReadTextureAsync(filePath));
            if (IsDisposed)
                return;

            var bitmap = CreateBitmap(texture);
            var previous = pictureBox1.Image;
            pictureBox1.Image = bitmap;
            Data = texture;
            previous?.Dispose();
        }

        private static async Task<TextureData> ReadTextureAsync(string filePath)
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            switch (ext)
            {
                case ".ozj":
                    return await new OZJReader().Load(filePath);
                case ".ozt":
                    return await new OZTReader().Load(filePath);
                case ".ozp":
                    return await new OZPReader().Load(filePath);
                case ".ozb":
                    {
                        var texture = await new OZBReader().Load(filePath);
                        var rgba = new byte[checked(texture.Data.Length * 4)];
                        int offset = 0;
                        foreach (var color in texture.Data)
                        {
                            rgba[offset++] = color.R;
                            rgba[offset++] = color.G;
                            rgba[offset++] = color.B;
                            rgba[offset++] = color.A;
                        }

                        return FromRgba(texture.Width, texture.Height, rgba);
                    }
                case ".ozd":
                    {
                        var texture = await new OZDReader().Load(filePath);
                        var format = texture.Format switch
                        {
                            TextureSurfaceFormat.Dxt1 => CompressionFormat.Bc1WithAlpha,
                            TextureSurfaceFormat.Dxt3 => CompressionFormat.Bc2,
                            TextureSurfaceFormat.Dxt5 => CompressionFormat.Bc3,
                            _ => throw new NotSupportedException($"Unsupported texture format {texture.Format}")
                        };

                        _ = checked(texture.Width * texture.Height * 4);
                        var pixels = new BcDecoder().DecodeRaw(texture.Data, texture.Width, texture.Height, format);
                        return FromRgba(texture.Width, texture.Height, MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray());
                    }
                default:
                    throw new NotSupportedException($"Extension {ext} not supported");
            }
        }

        private static TextureData FromRgba(int width, int height, byte[] rgba) => new TextureData
        {
            Width = width,
            Height = height,
            Format = TextureSurfaceFormat.Color,
            Components = 4,
            Data = rgba
        };

        private static Bitmap CreateBitmap(TextureData texture)
        {
            int width = texture.Width;
            int height = texture.Height;
            int components = texture.Components;
            var data = texture.Data;
            if (width <= 0 || height <= 0 || components is not (3 or 4) ||
                texture.Format != TextureSurfaceFormat.Color || data.Length != checked(width * height * components))
                throw new InvalidDataException("Invalid RGB or RGBA texture data.");

            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            try
            {
                var bits = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
                try
                {
                    // Format32bppArgb stores bytes in BGRA order on Windows.
                    var row = new byte[checked(width * 4)];
                    int src = 0;
                    for (int y = 0; y < height; y++)
                    {
                        for (int dst = 0; dst < row.Length; dst += 4, src += components)
                        {
                            row[dst] = data[src + 2];
                            row[dst + 1] = data[src + 1];
                            row[dst + 2] = data[src];
                            row[dst + 3] = components == 4 ? data[src + 3] : (byte)255;
                        }

                        Marshal.Copy(row, 0, bits.Scan0 + y * bits.Stride, row.Length);
                    }
                }
                finally
                {
                    bitmap.UnlockBits(bits);
                }

                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        public void Export()
        {
            if (IsDisposed || Data == null || pictureBox1.Image is not Bitmap bitmap)
                return;

            var isPng = Data.Components == 4;
            using var dialog = new SaveFileDialog { Filter = isPng ? "PNG|*.png" : "JPG|*.jpg" };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                bitmap.Save(dialog.FileName, isPng ? ImageFormat.Png : ImageFormat.Jpeg);
        }
    }
}
