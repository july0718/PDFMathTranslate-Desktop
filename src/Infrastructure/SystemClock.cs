using PDFMathTranslate.Core.Abstractions;

namespace PDFMathTranslate.Infrastructure;

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
