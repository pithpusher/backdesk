using System.Text.Json.Nodes;

namespace Backdesk.Core;

/// <summary>Error codes of the contract shared by the CLI and (later) the MCP server.</summary>
public static class ErrorCodes
{
    public const string SessionNotFound = "session_not_found";
    public const string WrongMachine = "wrong_machine";
    public const string LeaseRequired = "lease_required";
    public const string LeaseHeldByOther = "lease_held_by_other";
    public const string LeaseExpired = "lease_expired";
    public const string HumanInControl = "human_in_control";
    public const string SessionPaused = "session_paused";
    public const string StaleObservation = "stale_observation";
    public const string ObservationExpired = "observation_expired";
    public const string AmbiguousTarget = "ambiguous_target";
    public const string TargetNotInSession = "target_not_in_session";
    public const string OutsideAuthorizedSurface = "outside_authorized_surface";
    public const string IsolationCheckFailed = "isolation_check_failed";
    public const string BackgroundInputUnavailable = "background_input_unavailable";
    public const string AppNotAllowed = "app_not_allowed";
    public const string PermissionDenied = "permission_denied";
    public const string ApprovalTimeout = "approval_timeout";
    public const string CaptureBlack = "capture_black";
    public const string CaptureTimeout = "capture_timeout";
    public const string WindowGone = "window_gone";
    public const string WindowMinimized = "window_minimized";
    public const string Unsupported = "unsupported";
    public const string WaitTimeout = "wait_timeout";
    public const string Cancelled = "cancelled";
    public const string InterruptedAmbiguous = "interrupted_ambiguous";
    public const string InvalidArgument = "invalid_argument";
    public const string InternalError = "internal_error";
    public const string WorkflowNotFound = "workflow_not_found";
    public const string WorkflowStepFailed = "workflow_step_failed";

    // code -> (retryable, handoffRecommended)
    private static readonly Dictionary<string, (bool Retry, bool Handoff)> Traits = new()
    {
        [SessionNotFound] = (false, false), [WrongMachine] = (false, false),
        [LeaseRequired] = (true, false), [LeaseHeldByOther] = (true, false), [LeaseExpired] = (true, false),
        [HumanInControl] = (true, false), [SessionPaused] = (true, false),
        [StaleObservation] = (true, false), [ObservationExpired] = (true, false),
        [AmbiguousTarget] = (false, false), [TargetNotInSession] = (false, false),
        [OutsideAuthorizedSurface] = (false, false), [IsolationCheckFailed] = (false, true),
        [BackgroundInputUnavailable] = (false, true), [AppNotAllowed] = (false, false),
        [PermissionDenied] = (false, false), [ApprovalTimeout] = (true, true),
        [CaptureBlack] = (true, true), [CaptureTimeout] = (true, false),
        [WindowGone] = (false, false), [WindowMinimized] = (false, true), [Unsupported] = (false, true),
        [WaitTimeout] = (true, false), [Cancelled] = (true, false), [InterruptedAmbiguous] = (false, true),
        [InvalidArgument] = (false, false), [InternalError] = (false, true),
        [WorkflowNotFound] = (false, false), [WorkflowStepFailed] = (false, false),
    };

    public static IReadOnlyCollection<string> All => Traits.Keys;

    public static bool IsKnown(string code) => Traits.ContainsKey(code);

    internal static (bool Retry, bool Handoff) TraitsOf(string code) =>
        Traits.TryGetValue(code, out var t) ? t : (false, true);
}

/// <summary>Error contract: {code, message, retryable, handoffRecommended, details}.</summary>
public sealed record BackdeskError(string Code, string Message, bool Retryable, bool HandoffRecommended, JsonObject? Details)
{
    public static BackdeskError Of(string code, string message, JsonObject? details = null)
    {
        var (retry, handoff) = ErrorCodes.TraitsOf(code);
        return new BackdeskError(code, message, retry, handoff, details);
    }

    public JsonObject ToJson() => new()
    {
        ["code"] = Code,
        ["message"] = Message,
        ["retryable"] = Retryable,
        ["handoffRecommended"] = HandoffRecommended,
        ["details"] = Details?.DeepClone() ?? new JsonObject(),
    };

    public static BackdeskError FromJson(JsonObject o) => new(
        (string?)o["code"] ?? ErrorCodes.InternalError,
        (string?)o["message"] ?? "",
        (bool?)o["retryable"] ?? false,
        (bool?)o["handoffRecommended"] ?? false,
        o["details"]?.DeepClone() as JsonObject);
}

/// <summary>Thrown anywhere in the workflow; the dispatcher turns it into the error contract.</summary>
public sealed class BackdeskException : Exception
{
    public BackdeskException(BackdeskError error) : base(error.Message) => Error = error;

    public BackdeskException(string code, string message, JsonObject? details = null)
        : this(BackdeskError.Of(code, message, details))
    {
    }

    public BackdeskError Error { get; }

    public string Code => Error.Code;
}
