using System;
using System.Linq;
using TickerQ.Utilities.Exceptions;

namespace TickerQ.Utilities.Models;

/// <summary>A validated request to persist on the selected execution when its rerun is acquired.</summary>
public sealed class TickerRerunRequest
{
    public string Function { get; }
    public ReadOnlyMemory<byte> Payload { get; }

    public TickerRerunRequest(string function, byte[] payload)
    {
        if (string.IsNullOrWhiteSpace(function))
            throw new TickerValidatorException("Select a function to update its request.");
        var bytes = payload?.ToArray() ?? Array.Empty<byte>();
        var validation = TickerRequestPayloadValidator.Validate(function, bytes);
        if (!validation.IsValid)
            throw new TickerValidatorException(string.Join(" ", validation.Errors.Select(error => error.Message)));
        Function = function;
        Payload = bytes;
    }
}
