using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Common.Data;

public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    private const string FallbackConnectionString =
        "Server=localhost;Database=TMS;Trusted_Connection=True;TrustServerCertificate=True;";

    public AppDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
        optionsBuilder.UseSqlServer(FallbackConnectionString);
        return new AppDbContext(optionsBuilder.Options, new DesignTimeCurrentUser());
    }

    private sealed class DesignTimeCurrentUser : ICurrentUser
    {
        public Guid? UserId
        {
            get { return null; }
        }

        public Guid? AdminId
        {
            get { return null; }
        }

        public SystemRole? Role
        {
            get { return null; }
        }

        public bool IsAuthenticated
        {
            get { return false; }
        }
    }
}
