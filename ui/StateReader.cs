using Microsoft.Win32.SafeHandles;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace StudioMute;

// All calls originate on the Settings dispatcher. The CLI resolves the
// resident (including portable installations) on startup or replacement.
// Settings may query state and operate a transient preview, never MIDI.
internal sealed class StateReader : IDisposable
{
    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle, uint flags,
        StringBuilder path, ref uint size);
    [DllImport("kernel32.dll")]
    static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("advapi32.dll")]
    static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    const uint QueryLimitedAndSynchronize = 0x00101000, TokenQuery = 8, WaitTimeout = 258;
    static readonly byte[] Query = "{\"op\":\"states\"}"u8.ToArray();
    static readonly byte[] Ack = [1];
    readonly byte[] buffer = new byte[16384];
    SafeProcessHandle? process;
    uint pid;
    long nextLookup;
    int failures;
    bool disposed;

    bool Alive => process is { IsClosed: false } && WaitForSingleObject(process, 0) == WaitTimeout;
    public bool PollDue => Environment.TickCount64 >= nextLookup;

    // Pin the verified process object across polls. Reusing an old PID must
    // never let another user, session or copy of the program supply state.
    public void Observe(JsonElement reply)
    {
        if (disposed || !reply.TryGetProperty("residentPid", out var property) ||
            property.ValueKind != JsonValueKind.Number || !property.TryGetUInt32(out var id) ||
            id == 0 || (id == pid && Alive)) return;
        Reset();
        var handle = OpenProcess(QueryLimitedAndSynchronize, false, id);
        try
        {
            if (handle.IsInvalid || !ProcessIdToSessionId(id, out var peer) ||
                !ProcessIdToSessionId((uint)Environment.ProcessId, out var current) || peer != current) return;
            uint length = 32768;
            var image = new StringBuilder((int)length);
            if (!QueryFullProcessImageNameW(handle, 0, image, ref length) ||
                !string.Equals(image.ToString(), Path.Combine(AppContext.BaseDirectory, "studiomute-core.exe"),
                    StringComparison.OrdinalIgnoreCase)) return;
            if (!OpenProcessToken(handle, TokenQuery, out var token)) return;
            using (token)
            using (var user = WindowsIdentity.GetCurrent(TokenAccessLevels.Query))
            using (var server = new WindowsIdentity(token.DangerousGetHandle()))
            {
                if (user.User is not { } me || server.User is not { } owner || !me.Equals(owner)) return;
            }
            process = handle;
            pid = id;
            nextLookup = failures = 0;
        }
        finally { if (process != handle) handle.Dispose(); }
    }

    void Reset()
    {
        process?.Dispose();
        process = null;
        pid = 0;
    }

    public async Task<string[]> ReadAsync(Func<Task<string[]>> resolve, bool explicitRequest)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Alive)
        {
            try { return await QueryAsync(); }
            catch (Exception ex) when (!disposed && ex is IOException or TimeoutException && !Alive)
            {
                // The server may exit between the first liveness check and
                // ConnectAsync. Resolve its replacement once, only for reads.
            }
        }
        Reset();
        // A stopped or inaccessible listener must not create a new process
        // every timer tick. A user-requested refresh can always retry now.
        if (!explicitRequest && !PollDue)
            throw new InvalidOperationException("后台未连接。");
        try { return await resolve(); }
        finally
        {
            if (!Alive)
            {
                nextLookup = Environment.TickCount64 + (2000L << Math.Min(++failures, 4));
            }
        }
    }

    readonly SemaphoreSlim requests = new(1,1);
    public bool Connected => Alive;
    public async Task<bool> PreviewActiveAsync(string token)
    {
        var response=await ExchangeAsync(JsonSerializer.SerializeToUtf8Bytes(new {op="preview-state",token}));
        return response=="PREVIEW";
    }
    public async Task PreviewAsync(string op,string token,Rule? rule)
    {
        if(op is not ("preview" or "preview-update" or "preview-stop"))
            throw new ArgumentException(nameof(op));
        var bytes=rule==null ? JsonSerializer.SerializeToUtf8Bytes(new {op,token})
            : JsonSerializer.SerializeToUtf8Bytes(new {op,token,rule});
        if(bytes.Length>256*1024)throw new InvalidOperationException("预览内容过大，请减少浮窗条目。");
        var response=await ExchangeAsync(bytes);
        if(response!=(op=="preview-stop"?"STOPPED":"PREVIEW"))throw new InvalidDataException("后台未确认预览。");
    }
    async Task<string[]> QueryAsync() =>
        JsonSerializer.Deserialize<string[]>(await ExchangeAsync(Query)) ?? [];

    async Task<string> ExchangeAsync(byte[] request)
    {
        await requests.WaitAsync();
        try{
            if(disposed||!Alive)throw new InvalidOperationException("后台已退出。");
            return await SendAsync(request);
        }finally{requests.Release();}
    }

    async Task<string> SendAsync(byte[] request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var pipe = new NamedPipeClientStream(".", $"StudioMute.Host.{pid}",
            PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        var token = timeout.Token;
        await pipe.ConnectAsync(200, token);
        if (!Alive || !GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) || server != pid)
            throw new InvalidOperationException("后台身份已改变。");
        pipe.ReadMode = PipeTransmissionMode.Message;
        await pipe.WriteAsync(request, token);
        int bytes = await pipe.ReadAsync(buffer, token);
        if (bytes == 0 || !pipe.IsMessageComplete) throw new InvalidDataException("后台响应不完整。");
        await pipe.WriteAsync(Ack, token);
        using var response = JsonDocument.Parse(buffer.AsMemory(0, bytes));
        var root = response.RootElement;
        if (!root.TryGetProperty("Ok", out var result))
            throw new InvalidOperationException(root.GetProperty("Err").GetString());
        return result.GetString()??throw new InvalidDataException("后台响应为空。");
    }

    public void Dispose()
    {
        disposed = true;
        Reset();
    }
}
