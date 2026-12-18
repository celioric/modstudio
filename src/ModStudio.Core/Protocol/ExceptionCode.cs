namespace ModStudio.Core.Protocol;

/// <summary>Códigos de exceção Modbus.</summary>
public enum ExceptionCode : byte
{
    IllegalFunction                    = 0x01,
    IllegalDataAddress                 = 0x02,
    IllegalDataValue                   = 0x03,
    ServerDeviceFailure                = 0x04,
    Acknowledge                        = 0x05,
    ServerDeviceBusy                   = 0x06,
    NegativeAcknowledge                = 0x07,
    MemoryParityError                  = 0x08,
    GatewayPathUnavailable             = 0x0A,
    GatewayTargetDeviceFailedToRespond = 0x0B,
}

public static class ExceptionCodeInfo
{
    public static string Describe(byte code) => code switch
    {
        0x01 => Strings.ExcD_01,
        0x02 => Strings.ExcD_02,
        0x03 => Strings.ExcD_03,
        0x04 => Strings.ExcD_04,
        0x05 => Strings.ExcD_05,
        0x06 => Strings.ExcD_06,
        0x07 => Strings.ExcD_07,
        0x08 => Strings.ExcD_08,
        0x0A => Strings.ExcD_0A,
        0x0B => Strings.ExcD_0B,
        _    => UiLanguage.F(Strings.ExcD_Unknown, code),
    };
}
