using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Auth;
using SecurityStampValidator = TMS.Api.Common.Auth.SecurityStampValidator;

namespace TMS.Api.Features.Auth;

public sealed class LoginHandler
{
    public const string InvalidCredentialsMessage = "Invalid email or password.";

    private readonly AppDbContext _db;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly SecurityStampValidator _stampValidator;
    private readonly ILogger<LoginHandler> _logger;

    public LoginHandler(
        AppDbContext db,
        IPasswordHasher<User> passwordHasher,
        SecurityStampValidator stampValidator,
        ILogger<LoginHandler> logger)
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _stampValidator = stampValidator;
        _logger = logger;
    }

    public async Task<Result<AuthSessionResult>> HandleAsync(LoginRequest request, CancellationToken ct)
    {
        string normalizedEmail = request.Email.Trim().ToLowerInvariant();
        User? user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email == normalizedEmail, ct);

        if (user == null || !user.IsActive)
        {
            var dummyUser = new User
            {
                Email = "dummy@example.com",
                PasswordHash = AuthCrypto.DummyHash
            };
            _passwordHasher.VerifyHashedPassword(dummyUser, AuthCrypto.DummyHash, request.Password);
            return Result<AuthSessionResult>.Fail(StatusCodes.Status401Unauthorized, InvalidCredentialsMessage);
        }

        PasswordVerificationResult verifyResult = _passwordHasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            request.Password);

        if (verifyResult == PasswordVerificationResult.Failed)
        {
            return Result<AuthSessionResult>.Fail(StatusCodes.Status401Unauthorized, InvalidCredentialsMessage);
        }

        if (verifyResult == PasswordVerificationResult.SuccessRehashNeeded)
        {
            await TryRehashPasswordAsync(user, request.Password, ct);
        }

        // Evict instead of Set so a concurrent deactivation/reset cannot be overwritten by stale auth state
        _stampValidator.Evict(user.Id);
        _logger.LogInformation("User {UserId} signed in", user.Id);

        bool isTeamLead = await UserRouteHelper.IsTeamLeadAsync(_db, user.Id, user.Role, ct);
        string defaultRoute = UserRouteHelper.ResolveDefaultRoute(user.Role, isTeamLead);

        var session = new AuthSessionResult
        {
            Id = user.Id,
            Email = user.Email,
            Role = user.Role,
            AdminId = user.AdminId,
            SecurityStamp = user.SecurityStamp,
            User = MapToUserDto(user, isTeamLead, defaultRoute)
        };
        return Result<AuthSessionResult>.Ok(session);
    }

    private async Task TryRehashPasswordAsync(User user, string password, CancellationToken ct)
    {
        try
        {
            string oldHash = user.PasswordHash;
            string newHash = _passwordHasher.HashPassword(user, password);

            // Conditional update avoids overwriting a concurrent password change or deactivation
            await _db.Users
                .Where(u => u.Id == user.Id && u.IsActive && u.PasswordHash == oldHash)
                .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.PasswordHash, newHash), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Skipped password rehash for user {UserId}",
                user.Id);
        }
    }

    private static UserDto MapToUserDto(User user, bool isTeamLead, string defaultRoute)
    {
        return new UserDto
        {
            Id = user.Id,
            Email = user.Email,
            Role = user.Role,
            AdminId = user.AdminId,
            MustChangePassword = user.MustChangePassword,
            IsTeamLead = isTeamLead,
            DefaultRoute = defaultRoute
        };
    }
}
