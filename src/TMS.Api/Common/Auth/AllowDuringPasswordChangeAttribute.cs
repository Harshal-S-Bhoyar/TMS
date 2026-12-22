namespace TMS.Api.Common.Auth;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class AllowDuringPasswordChangeAttribute : Attribute
{
}
