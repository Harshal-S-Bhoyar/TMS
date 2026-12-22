namespace TMS.Api.Common.Auth;

public static class Policies
{
    public const string SuperAdminOnly = "SuperAdminOnly";
    public const string AdminOrSuperAdmin = "AdminOrSuperAdmin";
}
