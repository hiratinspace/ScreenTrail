using ScreenTrail.Core.Review;
using ScreenTrail.Shared.Schema;

namespace ScreenTrail.Tests.Windows.Review;

/// <summary>Frames for the filmstrip tests: every frame shows the same image, every change succeeds, and a blur hands the image back.</summary>
internal sealed class SameImageForEveryFrame(byte[] image) : IReviewFrames
{
    public Task<byte[]?> ImageAsync(Frame frame, CancellationToken ct = default) => Task.FromResult<byte[]?>(image);

    public Task<bool> SetIncludedAsync(string frameId, bool included, CancellationToken ct = default) => Task.FromResult(true);

    public Task<bool> DeleteAsync(string frameId, CancellationToken ct = default) => Task.FromResult(true);

    public Task<byte[]?> BlurAsync(string frameId, MaskedRegion region, CancellationToken ct = default) => Task.FromResult<byte[]?>(image);
}
