using ClinicApi.Protection;
using ClinicApi.Security;

namespace ClinicApi.Dashboard;

public enum PasswordCheck
{
    Ok,
    Wrong,
    Locked,
}

/// <summary>Password sign-in and reauthentication, with the per-account lockout and the security log.</summary>
public sealed class DashboardAccess(StaffAccounts accounts, LoginProtection protection, SecurityLog log)
{
    /// <summary>
    /// Checks username and password. A username that doesn't exist gets exactly the same answers, including the
    /// lockout after <see cref="LoginProtection.MaxFailures"/> wrong attempts.
    /// </summary>
    public Task<(PasswordCheck Result, DashboardUser? User)> SignInAsync(string username, string password, CancellationToken ct) =>
        CheckAsync(username, password, SecurityEventTypes.LoginFailed, ct);

    /// <summary>Confirms the identity of someone already signed in. Wrong passwords count towards the lockout.</summary>
    public async Task<PasswordCheck> ReauthenticateAsync(DashboardUser user, string password, CancellationToken ct) =>
        (await CheckAsync(user.Username, password, SecurityEventTypes.ReauthenticationFailed, ct)).Result;

    private async Task<(PasswordCheck Result, DashboardUser? User)> CheckAsync(string username, string password, string failureEvent, CancellationToken ct)
    {
        var known = accounts.Find(username);
        // the username typed for an account that doesn't exist is not logged: it is sometimes the password, typed in the wrong field
        var logged = known?.Username;

        var (outcome, user) = protection.Try(username, () => accounts.Verify(username, password));
        switch (outcome)
        {
            case LoginOutcome.Succeeded:
                return (PasswordCheck.Ok, user);
            case LoginOutcome.Locked:
                await log.WriteAsync(failureEvent, logged, known is null ? "unknown user; locked" : "locked", ct);
                return (PasswordCheck.Locked, null);
        }

        await log.WriteAsync(failureEvent, logged, known is null ? "unknown user" : "wrong password", ct);
        if (outcome == LoginOutcome.Failed)
            return (PasswordCheck.Wrong, null);
        await log.WriteAsync(SecurityEventTypes.Lockout, logged,
            $"{LoginProtection.MaxFailures} wrong passwords; password sign-in paused for 15 min", ct);
        return (PasswordCheck.Locked, null);
    }
}
