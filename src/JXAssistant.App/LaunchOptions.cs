namespace JXAssistant.App;

public sealed record LaunchOptions(string? DataDirectory, string? SmokeReport, int SmokeDelayMilliseconds, bool ReminderActivation = false)
{
    public static LaunchOptions Parse(string[] arguments)
    {
        string? directory = null, report = null;
        var delay = 1000;
        var reminderActivation = false;
        for (var index = 0; index < arguments.Length; index++)
        {
            var argument = arguments[index];
            if (argument.StartsWith("----AppNotificationActivated:", StringComparison.Ordinal))
            {
                if (reminderActivation || argument.Length > 2048 || argument.Any(char.IsControl)) throw new ArgumentException("Invalid notification activation.");
                reminderActivation = true; continue;
            }
            if (index + 1 >= arguments.Length) throw new ArgumentException("Missing launch argument value.");
            var value = arguments[++index];
            switch (argument)
            {
                case "--data-dir": directory = value; break;
                case "--smoke-test": report = value; break;
                case "--smoke-delay-ms": delay = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException("Unknown launch argument.");
            }
        }
        if (report is not null && (directory is null || !Path.IsPathFullyQualified(report)))
            throw new ArgumentException("Smoke mode requires an absolute report path and an explicit data directory.");
        if (delay is < 250 or > 15000) throw new ArgumentOutOfRangeException(nameof(arguments));
        return new(directory, report, delay, reminderActivation);
    }
}