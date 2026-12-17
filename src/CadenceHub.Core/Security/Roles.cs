namespace CadenceHub.Core.Security;

/// <summary>
/// Application roles. Admin manages users and settings, Cadence Creator builds
/// cadences and templates, Rep works the Work Queue.
/// </summary>
public static class Roles
{
    public const string Admin = "Admin";
    public const string CadenceCreator = "CadenceCreator";
    public const string Rep = "Rep";

    /// <summary>Roles that may create and edit cadences and templates.</summary>
    public const string CadenceManagers = Admin + "," + CadenceCreator;

    public static readonly IReadOnlyList<string> All = [Admin, CadenceCreator, Rep];
}
