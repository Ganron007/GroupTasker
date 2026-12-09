using GroupTasker.Domain.Interfaces;

namespace GroupTasker.Infrastructure.Logging;

/// <summary>
/// Domain <see cref="ILogger"/> implementation backed by Serilog.
/// Disposing flushes and closes the underlying sinks (the instance passed
/// in is the root logger from <c>CreateLogger()</c>).
/// </summary>
public sealed class SerilogLogger : ILogger, IDisposable
{
    private readonly Serilog.ILogger _logger;
    private readonly Serilog.ILogger _root;

    public SerilogLogger(Serilog.ILogger logger)
    {
        _root = logger;
        _logger = logger.ForContext<SerilogLogger>();
    }

    public void Dispose() => (_root as IDisposable)?.Dispose();

    public void Debug(string messageTemplate, params object?[] propertyValues)
        => _logger.Debug(messageTemplate, propertyValues);

    public void Information(string messageTemplate, params object?[] propertyValues)
        => _logger.Information(messageTemplate, propertyValues);

    public void Warning(string messageTemplate, params object?[] propertyValues)
        => _logger.Warning(messageTemplate, propertyValues);

    public void Warning(Exception exception, string messageTemplate, params object?[] propertyValues)
        => _logger.Warning(exception, messageTemplate, propertyValues);

    public void Error(string messageTemplate, params object?[] propertyValues)
        => _logger.Error(messageTemplate, propertyValues);

    public void Error(Exception exception, string messageTemplate, params object?[] propertyValues)
        => _logger.Error(exception, messageTemplate, propertyValues);
}
