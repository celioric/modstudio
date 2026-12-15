namespace ModStudio.Core.Protocol;

/// <summary>
/// Confere uma resposta contra o pedido que a originou: função, byte count esperado e
/// eco dos campos nas escritas. Usado pelo mestre (resposta inválida = erro de
/// comunicação) e pelo analisador (aponta o par pedido/resposta inconsistente).
/// </summary>
public static class ResponseValidator
{
    public static IReadOnlyList<string> Check(ModbusPdu request, ModbusPdu response)
    {
        var errors = new List<string>();
        var rq = request.Span;
        var rs = response.Span;

        if ((response.RawFunction & 0x7F) != request.RawFunction)
        {
            errors.Add($"Função da resposta 0x{response.RawFunction & 0x7F:X2} difere da do pedido 0x{request.RawFunction:X2}.");
            return errors;
        }
        if (response.IsException) return errors;

        switch (request.RawFunction)
        {
            case 0x01: case 0x02:
                if (rq.Length >= 5 && rs.Length >= 2)
                {
                    int q = PduDecoder.U16(rq, 3), expected = (q + 7) / 8;
                    if (rs[1] != expected) errors.Add($"Byte count {rs[1]} da resposta; para {q} bits o esperado é {expected}.");
                }
                break;
            case 0x03: case 0x04:
                if (rq.Length >= 5 && rs.Length >= 2)
                {
                    int q = PduDecoder.U16(rq, 3);
                    if (rs[1] != q * 2) errors.Add($"Byte count {rs[1]} da resposta; para {q} registradores o esperado é {q * 2}.");
                }
                break;
            case 0x17:
                if (rq.Length >= 5 && rs.Length >= 2)
                {
                    int q = PduDecoder.U16(rq, 3);
                    if (rs[1] != q * 2) errors.Add($"Byte count {rs[1]} da resposta; para {q} registradores o esperado é {q * 2}.");
                }
                break;
            case 0x05: case 0x06: case 0x16:
                if (!rq.SequenceEqual(rs)) errors.Add("Resposta de escrita não é o eco do pedido.");
                break;
            case 0x0F: case 0x10:
                if (rq.Length >= 5 && rs.Length >= 5 && !rq[..5].SequenceEqual(rs[..5]))
                    errors.Add("Endereço/quantidade confirmados na resposta diferem do pedido.");
                break;
            case 0x08:
                if (rq.Length >= 3 && rs.Length >= 3 && !rq[..3].SequenceEqual(rs[..3]))
                    errors.Add("Sub-função da resposta difere da do pedido.");
                break;
        }
        return errors;
    }
}
