namespace ZetPDF.Core.Contracts;

/// <summary>Monitorowane foldery. Implementacja: ZetPDF.Security (Watching\FolderWatchService).</summary>
public interface IFolderWatchService
{
    /// <summary>Zaczyna pilnować włączonych folderów; woła powłoka po starcie programu (nie w trybach diagnostycznych).</summary>
    void Start();
}
