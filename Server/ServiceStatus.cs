using System.ServiceProcess;
using System.ComponentModel;
using System.Security.AccessControl;
using System.Security.Principal;

internal record ServiceStatus(string Label, bool Running = false)
{
    // The GUI needs only the public certificate fingerprint, never server.pfx or the data folder.
    internal static void ShareFingerprint(string data)
    {
        try
        {
            var file = new FileInfo(Path.Combine(data, "Fingerprint.txt"));
            var acl = file.GetAccessControl();
            acl.SetAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.Read, AccessControlType.Allow));
            file.SetAccessControl(acl);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Console.Error.WriteLine(e.Message);
        }
    }

    internal static ServiceStatus? From(ServiceControllerStatus state) => state switch
    {
        ServiceControllerStatus.Stopped => null,
        ServiceControllerStatus.Running => new("Dienst läuft", true),
        ServiceControllerStatus.StartPending => new("Dienst startet …"),
        ServiceControllerStatus.StopPending => new("Dienst wird beendet …"),
        _ => new("Dienst pausiert oder wechselt den Zustand")
    };

    internal static ServiceStatus? Read()
    {
        try
        {
            using var service = new ServiceController("LANlib");
            return From(service.Status);
        }
        catch (InvalidOperationException e) when (e.InnerException is Win32Exception { NativeErrorCode: 1060 })
        {
            return null; // No service installed. The standalone GUI is available.
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return new("Dienststatus nicht lesbar · Windows-Dienste prüfen");
        }
    }
}
