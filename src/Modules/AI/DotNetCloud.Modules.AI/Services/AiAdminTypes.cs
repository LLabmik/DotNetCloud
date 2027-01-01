namespace DotNetCloud.Modules.AI.Services;

/// <summary>Limits applied to administration operations requested through the assistant.</summary>
public static class AiAdminOperationLimits
{
    /// <summary>
    /// Maximum number of administration operations (read-only or proposed) the model may request
    /// for a single user message. Exceeding it aborts the turn.
    /// </summary>
    public const int MaxPerUserMessage = 3;
}

/// <summary>The outcome of switching one conversation's mode between <c>normal</c> and <c>admin</c>.</summary>
public enum AiConversationModeOutcome
{
    /// <summary>The conversation's mode was changed.</summary>
    Updated,

    /// <summary>The conversation does not exist or is not the caller's.</summary>
    NotFound,

    /// <summary>Switching to admin mode requires the Administrator role.</summary>
    AdministratorRequired,

    /// <summary>The requested mode is not <c>normal</c> or <c>admin</c>.</summary>
    InvalidMode
}

/// <summary>The result of a mode change request.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Mode">The conversation's mode after the request (unchanged when refused).</param>
public sealed record AiConversationModeResult(AiConversationModeOutcome Outcome, string Mode);

/// <summary>The outcome of confirming or declining a proposed administration operation.</summary>
public enum AiAdminConfirmationOutcome
{
    /// <summary>The proposal was approved and the operation ran.</summary>
    Executed,

    /// <summary>The proposal was declined; nothing changed.</summary>
    Declined,

    /// <summary>No pending confirmation exists for that tool-call id in this conversation.</summary>
    NotFound,

    /// <summary>Confirmations are only accepted in an admin-mode conversation.</summary>
    NotInAdminMode,

    /// <summary>Confirming requires the Administrator role.</summary>
    AdministratorRequired,

    /// <summary>The proposal had already been confirmed or declined.</summary>
    AlreadyDecided,

    /// <summary>The recorded proposal is not a valid mutating allowlisted operation.</summary>
    InvalidProposal
}

/// <summary>The result of a confirmation request.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Operation">The operation name from the proposal; empty when unknown.</param>
/// <param name="Success">Whether the executed operation succeeded.</param>
/// <param name="Message">The result text shown to the administrator (output or failure reason).</param>
public sealed record AiAdminConfirmationResult(
    AiAdminConfirmationOutcome Outcome,
    string Operation,
    bool Success,
    string Message);
