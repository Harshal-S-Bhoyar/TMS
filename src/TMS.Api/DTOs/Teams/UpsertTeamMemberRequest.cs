using System.ComponentModel.DataAnnotations;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.DTOs.Teams;

public sealed class UpsertTeamMemberRequest
{
    // Nullable so omitted JSON body fails model binding with 400 instead of defaulting to Member
    [Required]
    public TeamRole? Role { get; set; }
}
