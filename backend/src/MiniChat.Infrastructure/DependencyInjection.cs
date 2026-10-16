using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniChat.Application.Persistence;
using MiniChat.Infrastructure.Identity;
using MiniChat.Infrastructure.Persistence;

namespace MiniChat.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<MiniChatDbContext>(options =>
            options.UseNpgsql(DatabaseConfiguration.GetConnectionString(configuration)));
        services.AddIdentityCore<ApplicationUser>(options =>
        {
            options.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_";
        }).AddEntityFrameworkStores<MiniChatDbContext>();
        services.AddScoped<IRoomSequenceAllocator, PostgresRoomSequenceAllocator>();
        return services;
    }
}
