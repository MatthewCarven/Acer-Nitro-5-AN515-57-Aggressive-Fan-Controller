namespace FanController.Control;

/// <summary>Who decides the fans' speed. The 95 °C guard overrides every mode.</summary>
public enum ControlMode
{
    /// <summary>The curves in the config (the default).</summary>
    Curves,

    /// <summary>
    /// The curves, but neither fan ever below <see cref="FanControlLoop.MinimumPercent"/>, nor on auto.
    /// </summary>
    CurvesWithMinimum,

    /// <summary>Both fans at 100% custom (the tested path, not the firmware's own max mode).</summary>
    Max,

    /// <summary>The firmware's own auto curve; the sensors and the 95 °C guard keep running.</summary>
    FirmwareAuto,
}
