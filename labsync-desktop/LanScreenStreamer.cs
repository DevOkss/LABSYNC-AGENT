using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using labsync_lan;

namespace labsync_desktop
{
    public sealed class LanScreenStreamer : IDisposable
    {
        private readonly object _sync = new object();
        private CancellationTokenSource _cts;
        private Task _task;
        private string _streamId;

        private static readonly Lazy<ImageCodecInfo> JpegCodec = new Lazy<ImageCodecInfo>(() =>
        {
            foreach (var codec in ImageCodecInfo.GetImageEncoders())
            {
                if (string.Equals(codec.MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
                {
                    return codec;
                }
            }
            return null;
        });

        public bool IsRunning
        {
            get
            {
                lock (_sync)
                {
                    return _task != null && !_task.IsCompleted;
                }
            }
        }

        public void Start(
            string streamId,
            Func<LanMessage, CancellationToken, Task> send,
            CancellationToken connectionToken,
            Action<string> log)
        {
            if (send == null)
            {
                return;
            }

            Stop();

            var cts = CancellationTokenSource.CreateLinkedTokenSource(connectionToken);
            lock (_sync)
            {
                _cts = cts;
                _streamId = string.IsNullOrWhiteSpace(streamId) ? Guid.NewGuid().ToString("N") : streamId.Trim();
                var id = _streamId;
                _task = Task.Run(() => RunAsync(id, send, cts, log));
            }
        }

        public void Stop()
        {
            CancellationTokenSource cts;
            Task task;
            lock (_sync)
            {
                cts = _cts;
                task = _task;
                _cts = null;
                _task = null;
                _streamId = null;
            }

            if (cts == null)
            {
                return;
            }

            try { cts.Cancel(); } catch { }
            if (task != null)
            {
                task.ContinueWith(_ =>
                {
                    try { cts.Dispose(); } catch { }
                });
            }
            else
            {
                try { cts.Dispose(); } catch { }
            }
        }

        private async Task RunAsync(
            string streamId,
            Func<LanMessage, CancellationToken, Task> send,
            CancellationTokenSource cts,
            Action<string> log)
        {
            var token = cts.Token;
            long frameId = 0;
            var interval = TimeSpan.FromMilliseconds(1000.0 / LanMedia.ScreenFps);
            var lastErrorLogUtc = DateTime.MinValue;

            try
            {
                var bounds = Screen.PrimaryScreen.Bounds;
                while (!token.IsCancellationRequested)
                {
                    var started = DateTime.UtcNow;
                    try
                    {
                        var jpeg = CaptureJpeg(bounds);
                        if (jpeg != null && jpeg.Length > 0)
                        {
                            frameId++;
                            await SendFrameAsync(streamId, frameId, jpeg, send, token).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (DateTime.UtcNow - lastErrorLogUtc > TimeSpan.FromSeconds(10))
                        {
                            lastErrorLogUtc = DateTime.UtcNow;
                            log?.Invoke("Screen capture failed: " + ex.Message);
                        }
                    }

                    var elapsed = DateTime.UtcNow - started;
                    var delay = interval - elapsed;
                    if (delay > TimeSpan.Zero)
                    {
                        try
                        {
                            await Task.Delay(delay, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                log?.Invoke("Screen streaming stopped: " + ex.Message);
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_cts, cts))
                    {
                        _cts = null;
                        _task = null;
                        _streamId = null;
                    }
                }
            }
        }

        private static async Task SendFrameAsync(
            string streamId,
            long frameId,
            byte[] jpeg,
            Func<LanMessage, CancellationToken, Task> send,
            CancellationToken token)
        {
            var total = LanMedia.ChunkCount(jpeg.Length);
            if (total <= 0)
            {
                return;
            }

            for (var i = 0; i < total; i++)
            {
                token.ThrowIfCancellationRequested();
                var offset = i * LanMedia.ChunkBytes;
                var length = Math.Min(LanMedia.ChunkBytes, jpeg.Length - offset);
                var message = new LanMessage
                {
                    Type = LanMessageType.ScreenFrame,
                    TransferId = streamId,
                    FrameId = frameId,
                    ChunkIndex = i,
                    ChunkTotal = total,
                    Payload = Convert.ToBase64String(jpeg, offset, length),
                };
                await send(message, token).ConfigureAwait(false);
            }
        }

        private static byte[] CaptureJpeg(Rectangle bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return null;
            }

            using (var screen = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb))
            {
                using (var graphics = Graphics.FromImage(screen))
                {
                    graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
                }

                var targetWidth = Math.Min(bounds.Width, LanMedia.ScreenMaxWidth);
                if (targetWidth >= screen.Width)
                {
                    return EncodeJpeg(screen);
                }

                var targetHeight = Math.Max(1, (int)Math.Round(screen.Height * (double)targetWidth / screen.Width));
                using (var scaled = new Bitmap(targetWidth, targetHeight, PixelFormat.Format24bppRgb))
                {
                    using (var graphics = Graphics.FromImage(scaled))
                    {
                        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        graphics.SmoothingMode = SmoothingMode.HighQuality;
                        graphics.DrawImage(screen, 0, 0, targetWidth, targetHeight);
                    }
                    return EncodeJpeg(scaled);
                }
            }
        }

        private static byte[] EncodeJpeg(Bitmap bitmap)
        {
            using (var stream = new MemoryStream())
            {
                var codec = JpegCodec.Value;
                if (codec == null)
                {
                    bitmap.Save(stream, ImageFormat.Jpeg);
                }
                else
                {
                    using (var parameters = new EncoderParameters(1))
                    {
                        parameters.Param[0] = new EncoderParameter(
                            System.Drawing.Imaging.Encoder.Quality,
                            (long)LanMedia.ScreenJpegQuality);
                        bitmap.Save(stream, codec, parameters);
                    }
                }
                return stream.ToArray();
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
