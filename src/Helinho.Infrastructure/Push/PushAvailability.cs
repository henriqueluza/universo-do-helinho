using Helinho.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace Helinho.Infrastructure.Push;

/// <summary>O sinal de push desligado (ADR-0010 §8.5), lido da instância de opções que a subida validou.</summary>
public sealed class PushAvailability(IOptionsMonitor<PushOptions> options) : IPushAvailability
{
    public bool IsEnabled => !options.CurrentValue.IsOff;

    public int NoticeDailyLimit => options.CurrentValue.NoticeDailyLimit;
}
