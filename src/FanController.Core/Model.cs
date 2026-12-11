namespace FanController;

public enum Fan { Cpu, Gpu }

/// <summary>Fan modes, numbered as the firmware encodes them.</summary>
public enum FanMode { Auto = 1, Max = 2, Custom = 3 }

/// <summary>Temperature sources a fan rule can follow.</summary>
public enum Sensor { Cpu, Gpu, System }

/// <summary>The firmware refused a call or answered with something we can't use.</summary>
public sealed class FanHardwareException(string message, Exception? inner = null) : Exception(message, inner);
