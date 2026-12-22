using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Auth;

namespace TMS.Api.Features.Auth;

public sealed class GetMeHandler
{
    private readonly AppDbContext _db;
    private readonly SecurityStampValidator _stampValidator;

    public GetMeHandler(AppDbContext db, SecurityStampValidator stampValidator)
    {
        _db = db;
        _stampValidator = stampValidator;
    }

    public async Task<Result<UserDto>> HandleAsync(Guid userId, CancellationToken ct)
    {
        UserAuthState? state = await _stampValidator.GetOrLoadAsync(_db, userId, ct);
        if (state == null || !state.IsActive)
        {
            return Result<UserDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        UserDto? user = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId && u.IsActive)
            .Select(u => new UserDto
            {
                Id = u.Id,
                Email = u.Email,
                Role = u.Role,
                AdminId = u.AdminId,
                MustChangePassword = state.MustChangePassword
            })
            .FirstOrDefaultAsync(ct);

        if (user == null)
        {
            return Result<UserDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        return Result<UserDto>.Ok(user);
    }
}
