using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using labsync_lan;

namespace labsync_desktop
{
    public sealed class LanFileReceiver
    {
        public const string DefaultFolderName = "LabSync";

        private readonly object _sync = new object();
        private readonly string _directory;
        private readonly Dictionary<string, Incoming> _incoming = new Dictionary<string, Incoming>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _rejected = new Dictionary<string, string>(StringComparer.Ordinal);

        public LanFileReceiver(string directory = null)
        {
            _directory = string.IsNullOrWhiteSpace(directory)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Downloads",
                    DefaultFolderName)
                : directory;
        }

        public string DirectoryPath => _directory;

        public sealed class ReceiveResult
        {
            public bool Ok { get; set; }
            public string FilePath { get; set; }
            public string Message { get; set; }
        }

        private sealed class Incoming
        {
            public string TransferId;
            public string FinalName;
            public string TempPath;
            public long Size;
            public int ChunkTotal;
            public int NextIndex;
            public long BytesWritten;
            public FileStream Stream;
            public SHA256 Hash;
        }

        public void Begin(LanMessage message)
        {
            if (message == null)
            {
                return;
            }

            var transferId = (message.TransferId ?? string.Empty).Trim();
            if (transferId.Length == 0 || transferId.Length > 64)
            {
                return;
            }

            var name = SanitizeFileName(message.FileName);
            var size = message.FileSize ?? -1;
            var total = message.ChunkTotal ?? -1;
            string error = null;

            if (name == null)
            {
                error = "Invalid file name.";
            }
            else if (size < 0)
            {
                error = "Invalid file size.";
            }
            else if (size > LanMedia.MaxFileBytes)
            {
                error = "File exceeds the maximum allowed size.";
            }
            else
            {
                var expected = LanMedia.ChunkCount(size);
                if (expected < 0)
                {
                    error = "File is too large.";
                }
                else if (total != expected)
                {
                    error = "Chunk count does not match the file size.";
                }
            }

            lock (_sync)
            {
                _rejected.Remove(transferId);
                Incoming existing;
                if (_incoming.TryGetValue(transferId, out existing))
                {
                    AbortLocked(existing);
                    _incoming.Remove(transferId);
                }

                if (error != null)
                {
                    _rejected[transferId] = error;
                    return;
                }

                try
                {
                    Directory.CreateDirectory(_directory);
                    var tempPath = Path.Combine(_directory, ".labsync-" + Guid.NewGuid().ToString("N") + ".part");
                    var incoming = new Incoming
                    {
                        TransferId = transferId,
                        FinalName = name,
                        TempPath = tempPath,
                        Size = size,
                        ChunkTotal = total,
                        NextIndex = 0,
                        BytesWritten = 0,
                        Stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None),
                        Hash = SHA256.Create(),
                    };
                    _incoming[transferId] = incoming;
                }
                catch (Exception ex)
                {
                    _rejected[transferId] = "Could not open destination: " + ex.Message;
                }
            }
        }

        public void Chunk(LanMessage message)
        {
            if (message == null)
            {
                return;
            }

            var transferId = (message.TransferId ?? string.Empty).Trim();
            if (transferId.Length == 0)
            {
                return;
            }

            lock (_sync)
            {
                Incoming incoming;
                if (!_incoming.TryGetValue(transferId, out incoming))
                {
                    return;
                }

                try
                {
                    var index = message.ChunkIndex ?? -1;
                    if (index != incoming.NextIndex)
                    {
                        FailLocked(incoming, "Chunks arrived out of order.");
                        return;
                    }

                    var payload = message.Payload ?? string.Empty;
                    if (payload.Length == 0)
                    {
                        FailLocked(incoming, "Received an empty chunk.");
                        return;
                    }

                    var data = Convert.FromBase64String(payload);
                    if (data.Length == 0 || data.Length > LanMedia.ChunkBytes)
                    {
                        FailLocked(incoming, "Received a chunk with an invalid size.");
                        return;
                    }
                    if (incoming.BytesWritten + data.Length > incoming.Size)
                    {
                        FailLocked(incoming, "Received more data than declared.");
                        return;
                    }

                    incoming.Stream.Write(data, 0, data.Length);
                    incoming.Hash.TransformBlock(data, 0, data.Length, null, 0);
                    incoming.BytesWritten += data.Length;
                    incoming.NextIndex++;
                }
                catch (Exception ex)
                {
                    FailLocked(incoming, "File transfer failed: " + ex.Message);
                }
            }
        }

        public ReceiveResult End(LanMessage message)
        {
            var transferId = message == null ? null : (message.TransferId ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(transferId))
            {
                return Failed("Missing transfer id.");
            }

            lock (_sync)
            {
                Incoming incoming;
                if (!_incoming.TryGetValue(transferId, out incoming))
                {
                    string reason;
                    if (_rejected.TryGetValue(transferId, out reason))
                    {
                        _rejected.Remove(transferId);
                        return Failed(reason);
                    }
                    return Failed("Unknown or expired file transfer.");
                }

                _incoming.Remove(transferId);

                if (incoming.NextIndex != incoming.ChunkTotal || incoming.BytesWritten != incoming.Size)
                {
                    AbortLocked(incoming);
                    return Failed("File transfer ended before all chunks arrived.");
                }

                string actualHash;
                try
                {
                    incoming.Hash.TransformFinalBlock(new byte[0], 0, 0);
                    actualHash = LanMedia.ToHex(incoming.Hash.Hash);
                }
                catch (Exception ex)
                {
                    AbortLocked(incoming);
                    return Failed("Could not verify the file: " + ex.Message);
                }

                var expectedHash = (message.Sha256 ?? string.Empty).Trim();
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    AbortLocked(incoming);
                    return Failed("Checksum mismatch; the file was discarded.");
                }

                try
                {
                    incoming.Stream.Dispose();
                    incoming.Hash.Dispose();
                }
                catch
                {
                }

                try
                {
                    var finalPath = UniquePath(_directory, incoming.FinalName);
                    File.Move(incoming.TempPath, finalPath);
                    return new ReceiveResult
                    {
                        Ok = true,
                        FilePath = finalPath,
                        Message = "Saved to " + finalPath,
                    };
                }
                catch (Exception ex)
                {
                    TryDelete(incoming.TempPath);
                    return Failed("Could not save the file: " + ex.Message);
                }
            }
        }

        public void Cancel(LanMessage message)
        {
            var transferId = message == null ? null : (message.TransferId ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(transferId))
            {
                return;
            }

            lock (_sync)
            {
                Incoming incoming;
                if (_incoming.TryGetValue(transferId, out incoming))
                {
                    _incoming.Remove(transferId);
                    AbortLocked(incoming);
                }
                _rejected.Remove(transferId);
            }
        }

        public void AbortAll()
        {
            lock (_sync)
            {
                foreach (var incoming in _incoming.Values)
                {
                    AbortLocked(incoming);
                }
                _incoming.Clear();
                _rejected.Clear();
            }
        }

        private void FailLocked(Incoming incoming, string reason)
        {
            _incoming.Remove(incoming.TransferId);
            AbortLocked(incoming);
            _rejected[incoming.TransferId] = reason;
        }

        private static void AbortLocked(Incoming incoming)
        {
            try { incoming.Stream?.Dispose(); } catch { }
            try { incoming.Hash?.Dispose(); } catch { }
            TryDelete(incoming.TempPath);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }

        private static ReceiveResult Failed(string reason)
        {
            return new ReceiveResult { Ok = false, Message = reason };
        }

        private static string SanitizeFileName(string raw)
        {
            var name = (raw ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                return null;
            }

            var separator = name.LastIndexOfAny(new[] { '/', '\\' });
            if (separator >= 0)
            {
                name = name.Substring(separator + 1);
            }
            name = name.Trim().TrimEnd('.');
            if (name.Length == 0 || name == "." || name == "..")
            {
                return null;
            }

            var invalid = Path.GetInvalidFileNameChars();
            var chars = name.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0)
                {
                    chars[i] = '_';
                }
            }
            name = new string(chars).Trim().TrimEnd('.');
            if (name.Length == 0)
            {
                return null;
            }

            if (name.Length > 160)
            {
                var extension = Path.GetExtension(name);
                if (extension.Length > 20)
                {
                    extension = string.Empty;
                }
                name = name.Substring(0, 160 - extension.Length) + extension;
            }
            return name;
        }

        private static string UniquePath(string directory, string fileName)
        {
            var path = Path.Combine(directory, fileName);
            if (!File.Exists(path))
            {
                return path;
            }

            var baseName = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            for (var i = 1; i < 10000; i++)
            {
                var candidate = Path.Combine(directory, baseName + " (" + i + ")" + extension);
                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }
            return Path.Combine(directory, baseName + " (" + Guid.NewGuid().ToString("N").Substring(0, 8) + ")" + extension);
        }
    }
}
