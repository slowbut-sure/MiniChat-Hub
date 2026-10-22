using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniChat.Application.Persistence;
using MiniChat.Application.Authentication;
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
            options.Password.RequiredLength = 12;
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
        }).AddEntityFrameworkStores<MiniChatDbContext>().AddPasswordValidator<AccountPasswordValidator>();
        services.AddScoped<IRoomSequenceAllocator, PostgresRoomSequenceAllocator>();
        services.AddScoped<MiniChat.Application.Outbox.IOutboxStore, OutboxStore>();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IIdentityAccounts, IdentityAccounts>();
        services.AddScoped<IAccessTokenIssuer, JwtTokenIssuer>();
        services.AddScoped<AuthenticationService>();
        services.AddScoped<MiniChat.Application.Rooms.IRoomStore, RoomStore>();
        services.AddScoped<MiniChat.Application.Rooms.RoomService>();
        services.AddScoped<MiniChat.Application.Messages.IMessageStore, MessageStore>();
        services.AddScoped<MiniChat.Application.Messages.MessageService>();
        services.AddScoped<MiniChat.Application.Notifications.INotificationStore, NotificationStore>();
        services.AddScoped<MiniChat.Application.Notifications.NotificationService>();
        return services;
    }
}
