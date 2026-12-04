using System.IO.Ports;

namespace OnlineTestSystem.Hardware.Serial;

public sealed class SerialPortChannel : IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private SerialPort? _port;

    public bool IsOpen => _port?.IsOpen ?? false;
    public string PortName { get; private set; } = string.Empty;

    public event Action<string>? RawFrameLogged;

    public async Task OpenAsync(string portName, int baudRate, Parity parity, int dataBits, StopBits stopBits, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            CloseInternal();
            PortName = portName;
            _port = new SerialPort(portName, baudRate, parity, dataBits, stopBits)
            {
                ReadTimeout = 1000,
                WriteTimeout = 1000,
                NewLine = "\r\n",
                // VB6 四个 MSComm 全部 DTREnable = -1 'True（frmMain.frm:331/339/347/355、
                // frmDebug.frm:185/248/375/512）。不少 RS232/RS485 转换器靠 DTR 给收发器供电
                // 或做方向控制，.NET 默认 false 会导致换平台后整机通讯不上。
                DtrEnable = true,
                // VB6 未启用 RTS（MSComm 默认 False），保持一致
                RtsEnable = false
            };
            _port.Open();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task CloseAsync()
    {
        await _lock.WaitAsync();
        try
        {
            CloseInternal();
        }
        finally
        {
            _lock.Release();
        }
    }

    private void CloseInternal()
    {
        if (_port != null)
        {
            try
            {
                if (_port.IsOpen) _port.Close();
                _port.Dispose();
            }
            catch { }
            _port = null;
        }
    }

    public async Task<byte[]?> SendAndReceiveBytesAsync(
        byte[] request,
        int expectedMinBytes,
        int initialDelayMs = 40,
        int timeoutMs = 600,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_port == null || !_port.IsOpen) return null;

            _port.DiscardInBuffer();
            _port.Write(request, 0, request.Length);
            RawFrameLogged?.Invoke($"TX[{PortName}]: {BitConverter.ToString(request)}");

            if (initialDelayMs > 0)
                await Task.Delay(initialDelayMs, ct);

            var deadline = Environment.TickCount64 + timeoutMs;
            while (_port.BytesToRead < expectedMinBytes && Environment.TickCount64 < deadline)
            {
                await Task.Delay(10, ct);
            }

            int available = _port.BytesToRead;
            if (available <= 0) return null;

            var buffer = new byte[available];
            int read = _port.Read(buffer, 0, available);
            var actual = read == available ? buffer : buffer[..read];
            RawFrameLogged?.Invoke($"RX[{PortName}]: {BitConverter.ToString(actual)}");
            return actual;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<string?> SendAndReadLineAsync(
        string command,
        int timeoutMs = 400,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_port == null || !_port.IsOpen) return null;

            _port.DiscardInBuffer();
            _port.WriteLine(command);
            RawFrameLogged?.Invoke($"TX[{PortName}]: {command}");

            var deadline = Environment.TickCount64 + Math.Max(50, timeoutMs);
            var sb = new System.Text.StringBuilder();
            while (Environment.TickCount64 < deadline)
            {
                if (_port.BytesToRead > 0)
                {
                    sb.Append(_port.ReadExisting());
                    if (sb.ToString().Contains('\n'))
                        break;
                }
                await Task.Delay(15, ct);
            }

            if (_port.BytesToRead > 0)
                sb.Append(_port.ReadExisting());

            var data = sb.ToString();
            if (!string.IsNullOrEmpty(data))
                RawFrameLogged?.Invoke($"RX[{PortName}]: {data.Trim()}");
            return string.IsNullOrEmpty(data) ? null : data;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        _lock.Dispose();
    }
}
