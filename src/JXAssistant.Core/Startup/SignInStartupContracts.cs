namespace JXAssistant.Core.Startup;

public enum SignInStartupStatus { NotRegistered, Registered, Conflict, Unavailable }

public sealed record SignInStartupSnapshot(SignInStartupStatus Status, string ExecutablePath, string DataDirectory, string CommandLine, string Message)
{
    public bool CanRegister => Status == SignInStartupStatus.NotRegistered;
    public bool CanRemove => Status == SignInStartupStatus.Registered;
}

public interface ISignInStartupRegistration
{
    Task<SignInStartupSnapshot> InspectAsync(CancellationToken cancellationToken = default);
    Task<SignInStartupSnapshot> ApplyAsync(bool register, SignInStartupSnapshot expected, CancellationToken cancellationToken = default);
}

public sealed class SignInStartupException(string message) : Exception(message);
