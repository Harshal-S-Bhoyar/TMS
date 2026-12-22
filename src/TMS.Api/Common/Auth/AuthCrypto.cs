using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Common.Auth;

public static class AuthCrypto
{
    // Static dummy hash mitigates login/OTP timing differences when a user does not exist
    public static readonly string DummyHash = CreateDummyHash();

    public static string HashResetToken(string resetToken)
    {
        byte[] hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(resetToken));
        return Convert.ToHexString(hashBytes);
    }

    private static string CreateDummyHash()
    {
        var hasher = new PasswordHasher<User>();
        var dummyUser = new User
        {
            Email = "dummy@example.com",
            PasswordHash = string.Empty
        };
        string randomInput = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return hasher.HashPassword(dummyUser, randomInput);
    }
}
