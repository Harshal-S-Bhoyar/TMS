using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.SuperAdmin;

namespace TMS.Api.Features.SuperAdmin;

public sealed class CreateAdminHandler
{
    private readonly AppDbContext _db;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly ILogger<CreateAdminHandler> _logger;

    public CreateAdminHandler(
        AppDbContext db,
        IPasswordHasher<User> passwordHasher,
        ILogger<CreateAdminHandler> logger)
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _logger = logger;
    }

    public async Task<Result<AdminDto>> HandleAsync(CreateAdminRequest request, CancellationToken ct)
    {
        if (!PasswordRules.IsValid(request.Password))
        {
            return Result<AdminDto>.Fail(StatusCodes.Status400BadRequest, PasswordRules.ValidationErrorMessage);
        }

        string normalizedEmail = request.Email.Trim().ToLowerInvariant();
        bool emailExists = await _db.Users
            .AsNoTracking()
            .AnyAsync(u => u.Email == normalizedEmail, ct);

        if (emailExists)
        {
            return Result<AdminDto>.Fail(
                StatusCodes.Status409Conflict,
                "An account with this email already exists.");
        }

        var admin = new User
        {
            Id = Guid.CreateVersion7(),
            Email = normalizedEmail,
            PasswordHash = string.Empty,
            Role = SystemRole.Admin,
            AdminId = null,
            IsActive = true,
            MustChangePassword = true,
            SecurityStamp = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.UtcNow
        };
        admin.PasswordHash = _passwordHasher.HashPassword(admin, request.Password);

        _db.Users.Add(admin);
        await _db.SaveChangesAsync(ct);

        _logger.LogInformation("Admin account {AdminId} created", admin.Id);

        var dto = new AdminDto
        {
            Id = admin.Id,
            Email = admin.Email,
            IsActive = admin.IsActive,
            TeamCount = 0,
            ActiveUserCount = 0,
            CreatedAt = admin.CreatedAt
        };
        return Result<AdminDto>.Ok(dto);
    }
}
