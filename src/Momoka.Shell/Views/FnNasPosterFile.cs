using Microsoft.UI;
using Momoka.FnNas;
using Windows.Storage.Pickers;

namespace Momoka.Shell.Views;

/// <summary>库封面的图片选择器：只收 JPG/PNG/WebP 且不超过 10 MB，规则与 Core 的上传校验同一份。</summary>
internal static class FnNasPosterFile
{
    internal static async Task<(string Name, byte[] Bytes)?> PickAsync(XamlRoot root)
    {
        var window = root.ContentIslandEnvironment.AppWindowId;
        if (window.Value == 0) throw new InvalidOperationException("无法打开这个窗口的文件选择器");
        var picker = new FileOpenPicker();
        foreach (var extension in FnNasPosterUpload.Extensions) picker.FileTypeFilter.Add(extension);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Win32Interop.GetWindowFromWindowId(window));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return null;
        var properties = await file.GetBasicPropertiesAsync();
        if (properties.Size is 0 or > FnNasPosterUpload.MaxBytes) throw new ArgumentException("请选择 10 MB 以内的图片");
        using var stream = await file.OpenReadAsync();
        if (stream.Size is 0 or > FnNasPosterUpload.MaxBytes) throw new ArgumentException("请选择 10 MB 以内的图片");
        var bytes = new byte[(int)stream.Size];
        using var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
        var read = await reader.LoadAsync((uint)bytes.Length);
        if (read != bytes.Length) throw new IOException("图片未读取完整，请重新选择");
        reader.ReadBytes(bytes);
        FnNasPosterUpload.Validate(bytes, file.Name);
        return (file.Name, bytes);
    }
}
