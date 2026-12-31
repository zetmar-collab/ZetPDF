namespace ZetPDF.Core.Contracts;

/// <summary>Monitorowane foldery. Implementacja: ZetPDF.Security (Watching\FolderWatchService).</summary>
public sealed record WatchBatch(int Done, int Failed);

public interface IFolderWatchService
{
    /// <summary>Zaczyna pilnować włączonych folderów; woła powłoka po starcie programu (nie w trybach diagnostycznych).</summary>
    void Start();

    /// <summary>Po przetworzeniu kolejki: ile plików się udało, a ile nie; na wątku roboczym.</summary>
    event EventHandler<WatchBatch>? BatchFinished;
}
