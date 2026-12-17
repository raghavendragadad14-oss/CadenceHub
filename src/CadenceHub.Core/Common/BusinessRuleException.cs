namespace CadenceHub.Core.Common;

/// <summary>
/// Thrown when an action breaks a business rule (e.g. completing a step twice).
/// The message is written for the user and is safe to show on screen.
/// </summary>
public class BusinessRuleException(string message) : Exception(message);
