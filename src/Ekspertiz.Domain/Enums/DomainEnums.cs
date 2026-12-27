namespace Ekspertiz.Domain.Enums;

public enum HardwareCategory
{
    Motherboard,
    Processor,
    Graphics,
    Memory,
    Storage,
    Display,
    PowerAndBattery,
    Cooling,
    Peripheral
}

public enum DashboardScanState
{
    Idle,
    Scanning,
    Ready,
    PartialAccess,
    Empty,
    DisconnectedWarning,
    Error
}

public enum IdentityConfidence
{
    Definite,
    Ambiguous
}

public enum DeviceConnectionStatus
{
    Connected,
    Disconnected
}

public enum DeviceTestStatus
{
    Untested,
    TestedPass,
    TestedWithObservations,
    Interrupted,
    AmbiguousPendingConfirmation
}

public enum AttemptExecutionState
{
    Running,
    Completed,
    Cancelled,
    TimedOut,
    InterruptedByHardwareChange,
    StoppedBySafetyGuard,
    Failed
}

public enum FindingOutcome
{
    Pass,
    ObservationNoted,
    Warning,
    Issue,
    Unmeasurable,
    NotApplicable
}

public enum DataSourceKind
{
    WindowsSystemApi,
    WmiCim,
    UserObservation
}

public enum DisplayTestColor
{
    Black,
    White,
    Red,
    Green,
    Blue
}
