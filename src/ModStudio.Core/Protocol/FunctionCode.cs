namespace ModStudio.Core.Protocol;

/// <summary>Códigos de função Modbus (Modbus Application Protocol V1.1b3).</summary>
public enum FunctionCode : byte
{
    ReadCoils                  = 0x01,
    ReadDiscreteInputs         = 0x02,
    ReadHoldingRegisters       = 0x03,
    ReadInputRegisters         = 0x04,
    WriteSingleCoil            = 0x05,
    WriteSingleRegister        = 0x06,
    ReadExceptionStatus        = 0x07,
    Diagnostics                = 0x08,
    GetCommEventCounter        = 0x0B,
    GetCommEventLog            = 0x0C,
    WriteMultipleCoils         = 0x0F,
    WriteMultipleRegisters     = 0x10,
    ReportServerId             = 0x11,
    ReadFileRecord             = 0x14,
    WriteFileRecord            = 0x15,
    MaskWriteRegister          = 0x16,
    ReadWriteMultipleRegisters = 0x17,
    ReadFifoQueue              = 0x18,
    EncapsulatedInterface      = 0x2B,
}

public static class FunctionCodeInfo
{
    /// <summary>Bit 7 ligado no código de função indica resposta de exceção.</summary>
    public const byte ExceptionFlag = 0x80;

    public static bool IsKnown(byte fc) => Enum.IsDefined(typeof(FunctionCode), (byte)(fc & 0x7F));

    /// <summary>Nome curto para a tela do analisador, ex.: "03 Read Holding Registers".</summary>
    public static string Describe(byte fc)
    {
        byte baseFc = (byte)(fc & 0x7F);
        string name = baseFc switch
        {
            0x01 => "Read Coils",
            0x02 => "Read Discrete Inputs",
            0x03 => "Read Holding Registers",
            0x04 => "Read Input Registers",
            0x05 => "Write Single Coil",
            0x06 => "Write Single Register",
            0x07 => "Read Exception Status",
            0x08 => "Diagnostics",
            0x0B => "Get Comm Event Counter",
            0x0C => "Get Comm Event Log",
            0x0F => "Write Multiple Coils",
            0x10 => "Write Multiple Registers",
            0x11 => "Report Server ID",
            0x14 => "Read File Record",
            0x15 => "Write File Record",
            0x16 => "Mask Write Register",
            0x17 => "Read/Write Multiple Registers",
            0x18 => "Read FIFO Queue",
            0x2B => "Encapsulated Interface (MEI)",
            _    => Strings.Fn_Unknown,
        };
        string s = $"{baseFc:X2} {name}";
        return (fc & ExceptionFlag) != 0 ? s + Strings.Fn_ExceptionTag : s;
    }
}
