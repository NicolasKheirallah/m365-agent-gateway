namespace M365Gateway.Infrastructure.Security;

/// <summary>Unix data-directory checks that do not mutate operator-managed permissions.</summary>
public static class UnixDataDirectoryPermissions
{
    private const UnixFileMode GroupOrOther =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    public static bool HasGroupOrOtherAccess(UnixFileMode mode) => (mode & GroupOrOther) != 0;
}
