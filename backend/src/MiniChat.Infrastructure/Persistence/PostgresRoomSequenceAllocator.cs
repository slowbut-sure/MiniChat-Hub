using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MiniChat.Application.Persistence;

namespace MiniChat.Infrastructure.Persistence;

public sealed class PostgresRoomSequenceAllocator(MiniChatDbContext context) : IRoomSequenceAllocator
{
    public async Task<long> NextAsync(Guid roomId, CancellationToken cancellationToken = default)
    {
        var transaction = context.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Sequence allocation requires an explicit transaction.");

        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = """
            UPDATE "ChatRooms"
            SET "LastMessageSequence" = "LastMessageSequence" + 1
            WHERE "Id" = @roomId
            RETURNING "LastMessageSequence"
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "roomId";
        parameter.Value = roomId;
        command.Parameters.Add(parameter);

        // UPDATE acquires a row lock held until the enclosing transaction ends.
        // Overflow and cancellation abort the operation; never allocate outside this transaction.
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is long sequence
            ? sequence
            : throw new KeyNotFoundException("Room not found.");
    }
}
