namespace TMS.Api.Common.Auth;

public static class Policies
{
    public const string SuperAdminOnly = "SuperAdminOnly";
    public const string AdminOrSuperAdmin = "AdminOrSuperAdmin";
    public const string TeamParticipant = "TeamParticipant";
    public const string TeamLeadOrHigher = "TeamLeadOrHigher";
    public const string TaskAssigneeOnly = "TaskAssigneeOnly";
}
