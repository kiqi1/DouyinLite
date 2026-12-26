using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace DouyinLite;

public sealed class VideoItem : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;
    private string _durationText = "";

    public required string FilePath { get; init; }
    public required string Title { get; init; }
    public required long SizeBytes { get; init; }
    public required DateTime AddedAt { get; init; }

    public string SizeText => SizeBytes switch
    {
        >= 1_073_741_824 => $"{SizeBytes / 1_073_741_824.0:F1} GB",
        >= 1_048_576 => $"{SizeBytes / 1_048_576.0:F1} MB",
        >= 1_024 => $"{SizeBytes / 1_024.0:F0} KB",
        _ => $"{SizeBytes} B"
    };

    public string FileName => Path.GetFileName(FilePath);

    public string DurationText
    {
        get => _durationText;
        set
        {
            if (_durationText == value) return;
            _durationText = value;
            OnPropertyChanged();
        }
    }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            _thumbnail = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasThumbnail));
        }
    }

    public bool HasThumbnail => _thumbnail != null;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
