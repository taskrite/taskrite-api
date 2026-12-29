namespace TaskRite.Api.Infrastructure.Calls;

// Ending calls because someone or something they depend on is gone: a logged-out user or a deleted product.
public sealed partial class CallRegistry
{
    public async Task EndUserAsync(int user)
    {
        Guid[] changed;
        lock (_gate)
        {
            var active = _sessions.Values.Where(session => session.Active && session.Occupies(user)).ToArray();
            foreach (var session in active)
            {
                if (session.IsGroup)
                    Leave(session, user);
                else
                    Close(session, CallStates.Ended);
            }
            changed = active.Select(session => session.Id).ToArray();
        }
        foreach (var id in changed)
            await NotifyAsync(id);
    }

    public async Task EndProductAsync(int productId)
    {
        Guid[] ended;
        lock (_gate)
        {
            var active = _sessions.Values.Where(session => session.Active && session.Conversation.ProductId == productId).ToArray();
            foreach (var session in active)
                Close(session, CallStates.Ended);
            ended = active.Select(session => session.Id).ToArray();
        }
        foreach (var id in ended)
            await NotifyAsync(id);
    }
}
