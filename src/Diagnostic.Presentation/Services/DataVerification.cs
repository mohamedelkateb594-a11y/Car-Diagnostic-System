using System.ComponentModel;

namespace Diagnostic.Presentation.Services;

/// <summary>How far the data of the current session can be trusted to come from a checked setup.</summary>
public enum VerificationLevel
{
    /// <summary>Nothing real is involved: a simulator.</summary>
    Simulated,

    /// <summary>A real device, but nothing records that this setup was checked against a real vehicle.</summary>
    Unverified,

    /// <summary>A real device that was checked against real hardware; needs a named source.</summary>
    VerifiedOnHardware,
}

/// <param name="Level">The level the source reports.</param>
/// <param name="SourceName">Who or what verified it (a test report, a bench log). Required for VerifiedOnHardware.</param>
/// <param name="Detail">Free text from the source, shown as written.</param>
public sealed record DataVerification(VerificationLevel Level, string? SourceName = null, string? Detail = null);

/// <summary>
/// Replaceable source of the verification status of the connected setup. The application ships with
/// <see cref="SessionVerificationSource"/>, which never reports a verified state; the device layer can register its own
/// implementation once it records verification, without any change to the screens.
/// </summary>
public interface IDataVerificationSource
{
    /// <summary>The status of the current session's setup; null when there is no session.</summary>
    DataVerification? Current { get; }

    event EventHandler? Changed;
}

/// <summary>
/// Default source: simulated sessions are Simulated, every other session is Unverified, because nothing in the
/// session says it was verified. It never reports VerifiedOnHardware.
/// </summary>
public sealed class SessionVerificationSource : IDataVerificationSource
{
    private readonly AppSession _session;

    public SessionVerificationSource(AppSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _session.PropertyChanged += OnSessionChanged;
    }

    public event EventHandler? Changed;

    public DataVerification? Current => !_session.IsActive
        ? null
        : _session.IsSimulated
            ? new DataVerification(VerificationLevel.Simulated)
            : new DataVerification(VerificationLevel.Unverified);

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSession.IsActive) or nameof(AppSession.IsSimulated) or nameof(AppSession.Info))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
