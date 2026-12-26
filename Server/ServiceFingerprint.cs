using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

// A local, read-only view of the public certificate pin for Windows sessions
// that cannot traverse the service's private ProgramData directory.
internal sealed class ServiceFingerprint(string name, SecurityIdentifier owner)
{
    internal static readonly ServiceFingerprint Local = new("LANlib.Server.Fingerprint.v1",
        new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null));

    internal async Task Serve(string pin, CancellationToken stop)
    {
        var digest = Convert.FromHexString(pin);
        var security = new PipeSecurity();
        security.SetOwner(owner);
        security.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 64, 64, security);
                await pipe.WaitForConnectionAsync(stop);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var request = new byte[1];
                if (await pipe.ReadAsync(request, timeout.Token) == 1 && request[0] == 1)
                {
                    await pipe.WriteAsync(digest, timeout.Token);
                    // Keep the response available until the client closes or times out.
                    _ = await pipe.ReadAsync(request, timeout.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Console.Error.WriteLine(e.Message);
                try { await Task.Delay(TimeSpan.FromMilliseconds(250), stop); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    internal async Task<string?> ReadAsync(CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeAccessRights.ReadWrite,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous, HandleInheritability.None);
            await pipe.ConnectAsync(600, limit.Token);
            // A matching pipe name alone does not authenticate the service.
            if (!owner.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))) return null;
            await pipe.WriteAsync(new byte[] { 1 }, limit.Token);
            var digest = new byte[32];
            await pipe.ReadExactlyAsync(digest, limit.Token);
            return Convert.ToHexString(digest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or TimeoutException or OperationCanceledException)
        {
            return null;
        }
    }
}
