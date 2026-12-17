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
        0x01 => "01 Função ilegal",
        0x02 => "02 Endereço de dado ilegal",
        0x03 => "03 Valor de dado ilegal",
        0x04 => "04 Falha no Slave (Data Server)",
        0x05 => "05 Reconhecido (processamento longo)",
        0x06 => "06 Slave (Data Server) ocupado",
        0x07 => "07 Reconhecimento negativo",
        0x08 => "08 Erro de paridade de memória",
        0x0A => "0A Caminho do gateway indisponível",
        0x0B => "0B Dispositivo alvo do gateway não respondeu",
        _    => $"{code:X2} Exceção desconhecida",
    };
}
