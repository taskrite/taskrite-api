namespace TaskRite.Api.Infrastructure.Messaging;

public interface IConsumerReadiness
{
    string WorkerName { get; }
    bool IsConsumerActive { get; }
}
