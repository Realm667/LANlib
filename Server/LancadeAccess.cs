using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;

// Only the local, elevated server executable can change permissions. No path,
// account or service name is accepted from a browser or the command line.
internal static class LancadeAccess
{
    internal const string Command = "--repair-lancade-access";
    static readonly SecurityIdentifier LocalService = new(WellKnownSidType.LocalServiceSid, null);
    const InheritanceFlags Children = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    internal static int Run()
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException("Windows-Administratorrechte erforderlich.");
            var starter = Path.Combine(ServiceStatus.Data, "LANlib.Service.exe");
            var registration = ServiceRegistration.Read(starter);
            Repair(registration.Games);
            return 0;
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, "LANlib · LANcade-Ordnerzugriff", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }

    internal static void Repair(string games)
    {
        var root = new DirectoryInfo(games);
        if (root.Parent == null || new DriveInfo(root.Root.FullName).DriveType != DriveType.Fixed)
            throw new IOException("Der Paketordner muss auf einem lokalen Laufwerk liegen.");
        for (var dir = root; dir != null; dir = dir.Parent) CheckDirectory(dir);

        var feed = new DirectoryInfo(Path.Combine(root.FullName, "lancade-github"));
        Directory.CreateDirectory(feed.FullName);
        CheckDirectory(feed);
        // Avoid propagating a new access rule through junctions or symlinks.
        foreach (var item in feed.EnumerateFileSystemInfos("*", new EnumerationOptions
                 { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }))
            RejectLink(item);

        Grant(feed);
        var side = new DirectoryInfo(Path.Combine(feed.FullName, "lancade.lanlib"));
        if (side.Exists) Grant(side); // Existing side folders may have inheritance disabled.
    }

    static void RejectLink(FileSystemInfo item)
    {
        if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Verknüpfung im LANcade-Pfad. Bitte prüfen: {item.FullName}");
    }

    static void CheckDirectory(DirectoryInfo directory)
    {
        directory.Refresh();
        if (!directory.Exists) throw new DirectoryNotFoundException(directory.FullName);
        RejectLink(directory);
    }

    static void Grant(DirectoryInfo directory)
    {
        CheckDirectory(directory);
        var acl = directory.GetAccessControl(AccessControlSections.Access);
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<FileSystemAccessRule>()
            .Where(rule => rule.IdentityReference.Equals(LocalService)).ToArray();
        if (rules.Any(rule => rule.AccessControlType == AccessControlType.Deny))
            throw new IOException($"Explizite Zugriffsverweigerung für LocalService. Bitte prüfen: {directory.FullName}");
        if (rules.Any(rule => rule.PropagationFlags == PropagationFlags.None && rule.InheritanceFlags == Children &&
            rule.FileSystemRights.HasFlag(FileSystemRights.Modify))) return;
        acl.AddAccessRule(new FileSystemAccessRule(LocalService, FileSystemRights.Modify,
            Children, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(acl);
    }
}
