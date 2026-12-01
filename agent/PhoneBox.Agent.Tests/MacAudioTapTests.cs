using System.Runtime.InteropServices;
using PhoneBox.Agent;
using Xunit;

/// <summary>The Mac's Spectrum bars tap: Core Audio's buffer lists read as mono, with the tap's stream only.</summary>
public sealed class MacAudioTapTests
{
    /// <summary>An AudioBufferList in unmanaged memory: one (channels, samples) per buffer. Frees everything on dispose.</summary>
    private sealed class BufferList : IDisposable
    {
        private readonly List<nint> _blocks = [];
        public nint Pointer { get; }

        public BufferList(params (int Channels, float[] Samples)[] buffers)
        {
            Pointer = Marshal.AllocHGlobal(8 + 16 * buffers.Length);
            _blocks.Add(Pointer);
            Marshal.WriteInt32(Pointer, buffers.Length);
            for (var b = 0; b < buffers.Length; b++)
            {
                var data = Marshal.AllocHGlobal(buffers[b].Samples.Length * 4);
                _blocks.Add(data);
                Marshal.Copy(buffers[b].Samples, 0, data, buffers[b].Samples.Length);
                var entry = Pointer + 8 + b * 16;
                Marshal.WriteInt32(entry, buffers[b].Channels);
                Marshal.WriteInt32(entry + 4, buffers[b].Samples.Length * 4);
                Marshal.WriteIntPtr(entry + 8, data);
            }
        }

        public void Dispose() { foreach (var block in _blocks) Marshal.FreeHGlobal(block); }
    }

    private static float[] Mono(BufferList list, int tapChannels)
    {
        float[] scratch = new float[1], mono = new float[1];
        var n = MacAudioTap.MonoFrom(list.Pointer, tapChannels, ref scratch, ref mono);
        return mono[..n];
    }

    [Fact]
    public void InterleavedStereoIsAveraged()
    {
        using var list = new BufferList((2, new float[] { 1f, 0f, 0.5f, 0.5f, -1f, -1f }));
        Assert.Equal(new float[] { 0.5f, 0.5f, -1f }, Mono(list, 2));
    }

    [Fact]
    public void OneBufferPerChannelIsAveraged()
    {
        using var list = new BufferList((1, new float[] { 1f, 0f }), (1, new float[] { 0f, 1f }));
        Assert.Equal(new float[] { 0.5f, 0.5f }, Mono(list, 2));
    }

    [Fact]
    public void AMicrophoneBeforeTheTapIsLeftOut()
    {
        // a headset as the clock device: its microphone comes first, the tap's stereo stream last
        using var list = new BufferList((1, new float[] { 9f, 9f }), (2, new float[] { 0.2f, 0.2f, 0.4f, 0.4f }));
        Assert.Equal(new float[] { 0.2f, 0.4f }, Mono(list, 2));
    }

    [Fact]
    public void AnEmptyListGivesNothing()
    {
        using var list = new BufferList();
        Assert.Empty(Mono(list, 2));
    }

    [Theory]
    [InlineData(0x21646576, "'!dev'")]
    [InlineData(-50, "-50")]
    public void StatusCodesReadAsCoreAudioLetters(int status, string expected) => Assert.Equal(expected, MacAudioTap.FourCc(status));
}
