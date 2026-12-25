namespace Athlon.Agent.App.Services.SlashCommands;

internal sealed class CompactSlashCommand : IComposerSlashCommand
{
    public string Name => "compact";
    public string Description => "Compact the current conversation context";

    public bool IsAvailable(ComposerSlashCommandContext context) =>
        !context.IsBusy && !context.IsCompacting && context.MessageCount > 0;

    public async ValueTask<ComposerSlashCommandResult> ExecuteAsync(
        ComposerSlashCommandContext context,
        CancellationToken cancellationToken = default)
    {
        var result = await context.CompactAsync(cancellationToken).ConfigureAwait(true);
        return new ComposerSlashCommandResult(true, result.StatusMessage);
    }
}

internal sealed class ClearSlashCommand : IComposerSlashCommand
{
    public string Name => "clear";
    public string Description => "Clear the current conversation context";

    public bool IsAvailable(ComposerSlashCommandContext context) => !context.IsBusy;

    public async ValueTask<ComposerSlashCommandResult> ExecuteAsync(
        ComposerSlashCommandContext context,
        CancellationToken cancellationToken = default)
    {
        await context.ClearContextAsync().ConfigureAwait(true);
        return new ComposerSlashCommandResult(true);
    }
}
