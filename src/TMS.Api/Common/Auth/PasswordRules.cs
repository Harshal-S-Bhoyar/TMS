namespace TMS.Api.Common.Auth;

public static class PasswordRules
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    public const string ValidationErrorMessage =
        "New password must be 8-128 characters and include uppercase, lowercase, and a digit.";

    public static bool IsValid(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return false;
        }

        if (password.Length < MinLength || password.Length > MaxLength)
        {
            return false;
        }

        bool hasUpper = false;
        bool hasLower = false;
        bool hasDigit = false;

        foreach (char ch in password)
        {
            if (ch >= 'A' && ch <= 'Z')
            {
                hasUpper = true;
            }
            else if (ch >= 'a' && ch <= 'z')
            {
                hasLower = true;
            }
            else if (ch >= '0' && ch <= '9')
            {
                hasDigit = true;
            }
        }

        return hasUpper && hasLower && hasDigit;
    }
}
