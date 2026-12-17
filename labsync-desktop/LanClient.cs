using System;
using System.Collections.Generic;
using System.IO;
using labsync_lan;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace labsync_desktop
{
    public class LanClient : IDisposable
    {
        private readonly LanSettings _settings;
        private readonly byte[] _key;
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);
        private readonly HashSet<string> _seenCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object _seenSync = new object();
        private readonly LanFileReceiver _fileReceiver = new LanFileReceiver();
        private readonly LanScreenStreamer _screenStreamer = new LanScreenStreamer();

        private CancellationTokenSource _cts;
        private TcpClient _tcp;
        private string _status = "Stopped";

        public event Action<string> Log;
        public event Action<string> StatusChanged;
        public event Action<string> FileReceived;

        public string Status => _status;
        public bool IsConnected { get; private set; }

        public LanClient(LanSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            settings.Normalize();

            if (!LanSettingsStore.TryReadSecret(settings.Secret, out _key))
            {
                throw new InvalidOperationException("LAN shared secret is missing or invalid.");
            }
            if (string.IsNullOrWhiteSpace(settings.HostAddress))
            {
                throw new InvalidOperationException("LAN host address is not configured.");
            }
        }

        public void Start()
        {
            if (_cts != null)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            SetStatus("Connecting");
            Task.Run(() => RunAsync(cts));
        }

        public void Stop()
        {
            var cts = _cts;
            _cts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }

            CloseTcp();
            IsConnected = false;
            SetStatus("Stopped");
        }

        private async Task RunAsync(CancellationTokenSource cts)
        {
            var token = cts.Token;
            var attempt = 0;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        await ConnectAndRunAsync(token);
                        attempt = 0;
                        CloseTcp();
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        CloseTcp();
                        if (!token.IsCancellationRequested)
                        {
                            Log?.Invoke("LAN host connection failed: " + ex.Message);
                        }
                    }

                    IsConnected = false;
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }

                    SetStatus("Reconnecting");
                    attempt++;
                    var delay = attempt <= 1 ? 2 : attempt == 2 ? 5 : 10;
                    if (delay > 30) delay = 30;
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(delay), token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
            finally
            {
                CloseTcp();
                IsConnected = false;
                if (ReferenceEquals(_cts, cts))
                {
                    _cts = null;
                }
                SetStatus("Stopped");
                cts.Dispose();
            }
        }

        private async Task ConnectAndRunAsync(CancellationToken token)
        {
            var tcp = new TcpClient { NoDelay = true };
            _tcp = tcp;

            var connect = tcp.ConnectAsync(_settings.HostAddress, _settings.Port);
            var completed = await Task.WhenAny(connect, Task.Delay(8000, token));
            if (!ReferenceEquals(completed, connect))
            {
                throw new TimeoutException("Timed out connecting to the LAN host.");
            }
            await connect;

            using (var stream = tcp.GetStream())
            using (var reader = new StreamReader(stream))
            using (var writer = new StreamWriter(stream) { AutoFlush = true })
            {
                var hello = BuildIdentity();
                hello.Type = LanMessageType.Hello;
                await SendAsync(writer, hello, token);

                var line = await ReadLineWithTimeoutAsync(reader, 8000, token);
                var welcome = Parse(line);
                if (welcome == null)
                {
                    throw new InvalidOperationException(
                        "LAN host reply could not be decoded (wire length " + (line == null ? 0 : line.Length) + ").");
                }
                if (!string.Equals(welcome.Type, LanMessageType.Welcome, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "LAN host replied with an unexpected message type '" + (welcome.Type ?? "(null)") + "'.");
                }

                IsConnected = true;
                SetStatus("Connected");
                Log?.Invoke("Connected to LAN host " + _settings.HostAddress + ":" + _settings.Port + ".");

                using (var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    var statusLoop = StatusLoopAsync(writer, connectionCts.Token);
                    try
                    {
                        while (!connectionCts.IsCancellationRequested)
                        {
                            var incomingLine = await reader.ReadLineAsync();
                            if (incomingLine == null)
                            {
                                break;
                            }

                            var message = Parse(incomingLine);
                            if (message == null)
                            {
                                continue;
                            }

                            await HandleMessageAsync(writer, message, connectionCts.Token);
                        }
                    }
                    finally
                    {
                        connectionCts.Cancel();
                        try { await statusLoop; } catch { }
                        _screenStreamer.Stop();
                        _fileReceiver.AbortAll();
                    }
                }
            }
        }

        private async Task StatusLoopAsync(StreamWriter writer, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var status = BuildIdentity();
                    status.Type = LanMessageType.Status;
                    await SendAsync(writer, status, token);
                }
                catch
                {
                    return;
                }

                try
                {
                    await Task.Delay(5000, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private async Task HandleMessageAsync(StreamWriter writer, LanMessage message, CancellationToken token)
        {
            if (string.Equals(message.Type, LanMessageType.Command, StringComparison.OrdinalIgnoreCase))
            {
                var commandId = message.CommandId ?? Guid.NewGuid().ToString("N");
                lock (_seenSync)
                {
                    if (!_seenCommands.Add(commandId))
                    {
                        return;
                    }
                    if (_seenCommands.Count > 500)
                    {
                        _seenCommands.Clear();
                        _seenCommands.Add(commandId);
                    }
                }

                Log?.Invoke("Received LAN command: " + message.CommandType);
                var result = await LanCommandHandler.ExecuteAsync(message.CommandType, message.Payload);
                result.CommandId = commandId;

                var response = BuildIdentity();
                response.Type = LanMessageType.Result;
                response.CommandId = commandId;
                response.CommandType = result.CommandType;
                response.Status = result.Status;
                response.Result = result.Result;

                try
                {
                    await SendAsync(writer, response, token);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    Log?.Invoke("Failed to send LAN command result: " + ex.Message);
                }
                return;
            }

            if (string.Equals(message.Type, LanMessageType.ScreenStart, StringComparison.OrdinalIgnoreCase))
            {
                var streamId = string.IsNullOrWhiteSpace(message.TransferId)
                    ? Guid.NewGuid().ToString("N")
                    : message.TransferId.Trim();
                Log?.Invoke("Screen view requested by the Master PC.");
                LanAuditLog.Write("LAN host", "screen_view", Environment.MachineName, "started");
                _screenStreamer.Start(
                    streamId,
                    (outgoing, ct) => SendAsync(writer, outgoing, ct),
                    token,
                    text => Log?.Invoke(text));
                return;
            }

            if (string.Equals(message.Type, LanMessageType.ScreenStop, StringComparison.OrdinalIgnoreCase))
            {
                _screenStreamer.Stop();
                Log?.Invoke("Screen view stopped by the Master PC.");
                LanAuditLog.Write("LAN host", "screen_view", Environment.MachineName, "stopped");
                return;
            }

            if (string.Equals(message.Type, LanMessageType.FileBegin, StringComparison.OrdinalIgnoreCase))
            {
                _fileReceiver.Begin(message);
                Log?.Invoke("Incoming file from Master PC: " + (message.FileName ?? string.Empty));
                return;
            }

            if (string.Equals(message.Type, LanMessageType.FileChunk, StringComparison.OrdinalIgnoreCase))
            {
                _fileReceiver.Chunk(message);
                return;
            }

            if (string.Equals(message.Type, LanMessageType.FileCancel, StringComparison.OrdinalIgnoreCase))
            {
                _fileReceiver.Cancel(message);
                return;
            }

            if (string.Equals(message.Type, LanMessageType.FileEnd, StringComparison.OrdinalIgnoreCase))
            {
                var received = _fileReceiver.End(message);
                if (received.Ok)
                {
                    Log?.Invoke("File received from Master PC: " + received.FilePath);
                    LanAuditLog.Write("LAN host", "file_share", Environment.MachineName, "Saved: " + received.FilePath);
                    try { FileReceived?.Invoke(received.FilePath); } catch { }
                }
                else
                {
                    Log?.Invoke("File share failed: " + received.Message);
                    LanAuditLog.Write("LAN host", "file_share", Environment.MachineName, "Failed: " + received.Message);
                }

                var response = BuildIdentity();
                response.Type = LanMessageType.Result;
                response.CommandId = (message.TransferId ?? string.Empty).Trim();
                response.CommandType = "file_share";
                response.Status = received.Ok ? "completed" : "failed";
                response.Result = received.Message;
                try
                {
                    await SendAsync(writer, response, token);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    Log?.Invoke("Failed to send file share result: " + ex.Message);
                }
                return;
            }

            if (string.Equals(message.Type, LanMessageType.Ping, StringComparison.OrdinalIgnoreCase))
            {
                var pong = BuildIdentity();
                pong.Type = LanMessageType.Pong;
                await SendAsync(writer, pong, token);
                return;
            }

            if (string.Equals(message.Type, LanMessageType.Welcome, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(message.Message))
            {
                Log?.Invoke("LAN host: " + message.Message);
            }
        }

        private LanMessage BuildIdentity()
        {
            var worker = AgentWorker.Current;
            var lockState = worker != null && !string.IsNullOrWhiteSpace(worker.LockState)
                ? worker.LockState
                : (LockStateStore.WasLocked() ? "locked" : "unlocked");

            return new LanMessage
            {
                ClientId = AgentConfig.DeviceIdentifier,
                Hostname = Environment.MachineName,
                LaboratoryCode = worker?.LaboratoryCode,
                UnitNumber = worker?.UnitNumber,
                Version = AgentConfig.AgentVersion,
                LockState = lockState,
                AgentStatus = worker?.Status ?? "unregistered",
            };
        }

        private async Task SendAsync(StreamWriter writer, LanMessage message, CancellationToken token)
        {
            message.SentUtc = DateTime.UtcNow;
            var wire = LanCrypto.Encrypt(JsonConvert.SerializeObject(message), _key);

            await _writeGate.WaitAsync(token);
            try
            {
                await writer.WriteLineAsync(wire);
                await writer.FlushAsync();
            }
            finally
            {
                _writeGate.Release();
            }
        }

        private LanMessage Parse(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.Length > LanCrypto.MaxWireBytes)
            {
                return null;
            }

            try
            {
                string json;
                if (!LanCrypto.TryDecrypt(line, _key, out json))
                {
                    return null;
                }
                return JsonConvert.DeserializeObject<LanMessage>(json);
            }
            catch
            {
                return null;
            }
        }

        private static async Task<string> ReadLineWithTimeoutAsync(StreamReader reader, int milliseconds, CancellationToken token)
        {
            var read = reader.ReadLineAsync();
            var delay = Task.Delay(milliseconds, token);
            var completed = await Task.WhenAny(read, delay);
            if (!ReferenceEquals(completed, read))
            {
                if (token.IsCancellationRequested)
                {
                    throw new OperationCanceledException(token);
                }
                throw new TimeoutException("Timed out waiting for the LAN host.");
            }
            return await read;
        }

        private void CloseTcp()
        {
            var tcp = _tcp;
            _tcp = null;
            if (tcp != null)
            {
                try { tcp.Close(); } catch { }
            }
        }

        private void SetStatus(string status)
        {
            if (string.Equals(_status, status, StringComparison.Ordinal))
            {
                return;
            }
            _status = status;
            StatusChanged?.Invoke(status);
        }

        public void Dispose()
        {
            Stop();
            try { _screenStreamer.Stop(); } catch { }
            try { _fileReceiver.AbortAll(); } catch { }
        }
    }
}
