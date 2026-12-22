using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Wpf
{
    internal sealed class ImageFilePreview : IFilePreview
    {
        public string Description => " Also reads PNG, JPEG and BMP images."
#if NIC_WINDOWS_DOCUMENTS
            + " Reads one PDF page as text and image. Set offset to the 1-based page number (default 1). OCR may be inaccurate."
#endif
            ;

        public bool Supports(string extension) => AttachmentReader.PictureTypes.Split(';').Contains("*" + extension.ToLowerInvariant());

        public async Task<McpToolResult> ReadAsync(string name, byte[] data, int page, CancellationToken cancellation)
        {
            try
            {
                var pages = 1;
                ChatAttachment result;
#if NIC_WINDOWS_DOCUMENTS
                if (Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    pages = WindowsDocument.PageCount(data);
                    if (page < 1 || page > pages)
                        return McpToolResult.Error("Page outside the PDF. Page count: " + pages);
                    result = (await WindowsDocument.PagesAsync(name, data, page, page).ConfigureAwait(false)).Single();
                }
                else
#endif
                    result = await AttachmentReader.DecodeAsync(name, data).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                return McpToolResult.OkWithImages(new { name, page, pages, text = result.Text }, new[] { result.Image });
            }
            catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is OutOfMemoryException))
            {
                return McpToolResult.Error("Could not decode the document: " + ex.Message);
            }
        }
    }
}
