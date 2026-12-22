#if NIC_WINDOWS_DOCUMENTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Chat;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using Windows.Data.Pdf;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace NetIntelligentChat.Wpf
{
    // Windows renders the drawings. PdfPig preserves the searchable text layer, including measurements.
    internal static class WindowsDocument
    {
        internal static async Task<string> OcrAsync(byte[] png)
        {
            try
            {
                var engine = OcrEngine.TryCreateFromUserProfileLanguages();
                if (engine == null)
                    return null;
                using (var input = new InMemoryRandomAccessStream())
                {
                    await input.WriteAsync(png.AsBuffer()).AsTask().ConfigureAwait(false);
                    input.Seek(0);
                    var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(input).AsTask().ConfigureAwait(false);
                    using (var bitmap = await decoder.GetSoftwareBitmapAsync().AsTask().ConfigureAwait(false))
                    {
                        if (Math.Max(bitmap.PixelWidth, bitmap.PixelHeight) > OcrEngine.MaxImageDimension)
                            return null;
                        var result = await engine.RecognizeAsync(bitmap).AsTask().ConfigureAwait(false);
                        return result.Lines.Count == 0 ? null : "OCR\n" + string.Join("\n", result.Lines.Select(l => l.Text));
                    }
                }
            }
            catch (Exception ex) when (ex is COMException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)
            {
                // OCR is optional. The composer labels image-only attachments before sending.
                return null;
            }
        }

        internal static int PageCount(byte[] bytes)
        {
            using (var document = UglyToad.PdfPig.PdfDocument.Open(bytes))
                return document.NumberOfPages;
        }

        internal static async Task<List<ChatAttachment>> PagesAsync(string name, byte[] bytes, int first, int last)
        {
            var pages = new List<ChatAttachment>();
            using (var input = new InMemoryRandomAccessStream())
            using (var text = UglyToad.PdfPig.PdfDocument.Open(bytes))
            {
                if (first < 1 || last < first || last > text.NumberOfPages || last - first >= AttachmentReader.MaxFiles)
                    throw AttachmentReader.Limit();
                await input.WriteAsync(bytes.AsBuffer()).AsTask().ConfigureAwait(false);
                input.Seek(0);
                var pdf = await PdfDocument.LoadFromStreamAsync(input).AsTask().ConfigureAwait(false);
                for (var number = first; number <= last; number++)
                {
                    var layer = ContentOrderTextExtractor.GetText(text.GetPage(number));
                    using (var page = pdf.GetPage((uint)(number - 1)))
                    using (var output = new InMemoryRandomAccessStream())
                    {
                        var scale = 1600 / Math.Max(1, Math.Max(page.Size.Width, page.Size.Height));
                        var options = new PdfPageRenderOptions
                        {
                            DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale),
                            DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale),
                        };
                        await page.RenderToStreamAsync(output, options).AsTask().ConfigureAwait(false);
                        if (output.Size > AttachmentReader.MaxBytes)
                            throw AttachmentReader.Limit();
                        output.Seek(0);
                        using (var stream = output.AsStreamForRead())
                        {
                            var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(stream,
                                System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile, System.Windows.Media.Imaging.BitmapCacheOption.OnDemand);
                            var image = AttachmentReader.Encode(decoder.Frames[0]);
                            pages.Add(await AttachmentReader.ImageAsync(name + " #" + number, image, layer).ConfigureAwait(false));
                        }
                        AttachmentReader.Validate(pages);
                    }
                }
            }
            return pages;
        }
    }
}
#endif
