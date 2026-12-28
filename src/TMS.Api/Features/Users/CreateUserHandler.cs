using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Users;

namespace TMS.Api.Features.Users;

public sealed class CreateUserHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly ILogger<CreateUserHandler> _logger;

    public CreateUserHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        IPasswordHasher<User> passwordHasher,
        ILogger<CreateUserHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _passwordHasher = passwordHasher;
        _logger = logger;
    }

    public async Task<Result<ManagedUserDto>> HandleAsync(CreateUserRequest request, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result<ManagedUserDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (!PasswordRules.IsValid(request.Password))
        {
            return Result<ManagedUserDto>.Fail(StatusCodes.Status400BadRequest, PasswordRules.ValidationErrorMessage);
        }

        Guid targetAdminId;
        if (_currentUser.Role == SystemRole.SuperAdmin)
        {
            if (!request.AdminId.HasValue || request.AdminId.Value == Guid.Empty)
            {
                return Result<ManagedUserDto>.Fail(StatusCodes.Status400BadRequest, "Target Admin ID is required.");
            }

            targetAdminId = request.AdminId.Value;
        }
        else
        {
            if (!_currentUser.AdminId.HasValue)
            {
                return Result<ManagedUserDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
            }

            // Admin callers ignore request.AdminId and stamp their own scope
            targetAdminId = _currentUser.AdminId.Value;
        }

        // Lock target Admin row so concurrent deactivation cannot leave an orphaned active user
        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        User? targetAdmin = await _db.Users
            .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {targetAdminId}")
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);

        if (targetAdmin == null || !targetAdmin.IsActive || targetAdmin.Role != SystemRole.Admin)
        {
            await transaction.RollbackAsync(ct);
            return Result<ManagedUserDto>.Fail(
                StatusCodes.Status422UnprocessableEntity,
                "Target Admin must be an active Admin account.");
        }

        string normalizedEmail = request.Email.Trim().ToLowerInvariant();
        bool emailExists = await _db.Users
            .AsNoTracking()
            .AnyAsync(u => u.Email == normalizedEmail, ct);

        if (emailExists)
        {
            await transaction.RollbackAsync(ct);
            return Result<ManagedUserDto>.Fail(
                StatusCodes.Status409Conflict,
                "An account with this email already exists.");
        }

        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Email = normalizedEmail,
            PasswordHash = string.Empty,
            Role = SystemRole.Standard,
            AdminId = targetAdminId,
            IsActive = true,
            MustChangePassword = true,
            SecurityStamp = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.UtcNow
        };
        user.PasswordHash = _passwordHasher.HashPassword(user, request.Password);

        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        _logger.LogInformation("Standard user {UserId} created under Admin {AdminId}", user.Id, targetAdminId);

        var dto = new ManagedUserDto
        {
            Id = user.Id,
            Email = user.Email,
            Role = user.Role,
            AdminId = targetAdminId,
            AdminEmail = targetAdmin.Email,
            AdminIsActive = targetAdmin.IsActive,
            IsActive = user.IsActive,
            MustChangePassword = user.MustChangePassword,
            IsTeamLead = false,
            CreatedAt = user.CreatedAt
        };
        return Result<ManagedUserDto>.Ok(dto);
    }
}
