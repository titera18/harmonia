using Harmonia.Domain.Common;

namespace Harmonia.Application;

public static class ApplicationErrors
{
    public static readonly Error QueueFull =
        new("analysis.queue_full", "Too many analyses in progress. Retry in a minute.", ErrorKind.Unavailable);
}
