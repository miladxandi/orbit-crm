namespace Orbit.Domain.Common;

/// <summary>
/// A refusal the business rules wrote for the person at the keyboard: the sentence is Persian and is
/// meant to be shown. That is the whole difference from an <see cref="InvalidOperationException"/> raised
/// by a library, which carries internal English text about strategies, providers and parameters — useful
/// to whoever runs the server, useless to a salesperson filling a form.
/// <para>
/// Deriving from <see cref="InvalidOperationException"/> keeps every existing handler working, in-process
/// and over HTTP; the API's error filter keys on this type to decide whether a sentence may leave the
/// server.
/// </para>
/// </summary>
public class BusinessRuleException(string message) : InvalidOperationException(message);
