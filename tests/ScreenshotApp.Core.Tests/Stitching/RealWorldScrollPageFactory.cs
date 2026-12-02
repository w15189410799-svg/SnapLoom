using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Tests.Stitching;

/// <summary>
/// 离线高保真合成三类高频真实桌面滚动布局：
/// 1) 长网页（浅色吸顶导航栏 + 居中文章列 + 两侧宽留白 + 滚动条）；
/// 2) 聊天窗口（微信/飞书风格：顶栏 + 大尺寸输入区底栏 + 大面积纯白/浅灰背景 + 两侧头像与消息气泡 + 闪烁光标）；
/// 3) 代码编辑器/终端（VS Code 深色主题：顶栏 + 底状态栏 + 左侧行号 + 语法高亮代码 + 滚动条滑块 + 闪烁光标）。
/// </summary>
internal static class RealWorldScrollPageFactory
{
    public static CapturedImage CreateLongWebArticleDocument(int width, int totalHeight, int seed = 1801)
    {
        int stride = width * 4;
        byte[] px = new byte[stride * totalHeight];
        FillRect(px, stride, width, totalHeight, 0, 0, width, totalHeight, 255, 255, 255);

        int marginX = Math.Max(40, width / 7);
        int colLeft = marginX;
        int colWidth = Math.Max(160, width - (marginX * 2) - 20);
        Random rng = new(seed);
        int y = 24;
        int section = 0;

        while (y < totalHeight - 28)
        {
            if (section % 6 == 0 && y + 48 < totalHeight)
            {
                // 章节大标题 + 细分隔线
                FillRect(px, stride, width, totalHeight, colLeft, y, Math.Min(colWidth - 40, rng.Next(180, colWidth)), 22, 34, 28, 22);
                FillRect(px, stride, width, totalHeight, colLeft, y + 30, colWidth, 1, 224, 220, 216);
                y += 46;
            }
            else if (section % 6 == 3 && y + 116 < totalHeight)
            {
                // 嵌入式浅灰代码块卡片 / 引用块
                FillRect(px, stride, width, totalHeight, colLeft, y, colWidth, 96, 245, 244, 242);
                FillRect(px, stride, width, totalHeight, colLeft, y, 4, 96, 232, 130, 38);
                for (int line = 0; line < 4; line++)
                {
                    int lineY = y + 12 + (line * 20);
                    DrawWordSegments(px, stride, width, totalHeight, colLeft + 18, lineY, colWidth - 36, 10, rng, 90, 72, 55);
                }

                y += 116;
            }
            else if (section % 6 == 5 && y + 132 < totalHeight)
            {
                // 图文卡片（带独特配色缩略图与右侧摘要）
                FillRect(px, stride, width, totalHeight, colLeft, y, colWidth, 110, 250, 248, 246);
                FillRect(px, stride, width, totalHeight, colLeft, y, colWidth, 1, 220, 220, 220);
                FillRect(px, stride, width, totalHeight, colLeft, y + 109, colWidth, 1, 220, 220, 220);
                FillRect(px, stride, width, totalHeight, colLeft + 10, y + 10, 116, 90,
                    (byte)rng.Next(60, 210), (byte)rng.Next(60, 210), (byte)rng.Next(60, 210));
                FillRect(px, stride, width, totalHeight, colLeft + 24, y + 26, rng.Next(36, 80), 22, 255, 255, 255);
                for (int line = 0; line < 3; line++)
                {
                    DrawWordSegments(px, stride, width, totalHeight, colLeft + 140, y + 18 + (line * 24), colWidth - 156, 11, rng, 65, 58, 52);
                }

                y += 134;
            }
            else
            {
                // 常规文章段落（2~4 行文字 + 真实段落留白）
                int lines = rng.Next(2, 5);
                for (int l = 0; l < lines && y + 18 < totalHeight; l++)
                {
                    int maxW = l == lines - 1 ? colWidth * 2 / 3 : colWidth;
                    DrawWordSegments(px, stride, width, totalHeight, colLeft, y, maxW, 10, rng, 55, 48, 42);
                    y += 20;
                }

                y += rng.Next(18, 34);
            }

            section++;
        }

        return new CapturedImage(new PixelRect(120, 80, width, totalHeight), width, totalHeight, stride, px);
    }

    public static CapturedImage SliceWebArticleViewport(
        CapturedImage contentDoc,
        int scrollY,
        int viewportHeight,
        int headerHeight,
        int scrollbarWidth,
        double scrollProgress)
    {
        int width = contentDoc.Width;
        int stride = width * 4;
        byte[] px = new byte[stride * viewportHeight];
        int dynH = viewportHeight - headerHeight;
        CopyDocumentBand(contentDoc, scrollY, px, stride, headerHeight, dynH);

        // 浅色吸顶导航栏（白色背景 + 品牌 Logo + 搜索框 + 底部 1px 淡分隔线）
        FillRect(px, stride, width, viewportHeight, 0, 0, width, headerHeight, 252, 251, 250);
        FillRect(px, stride, width, viewportHeight, 24, 14, 28, 28, 232, 130, 38);
        FillRect(px, stride, width, viewportHeight, 62, 19, 86, 18, 45, 40, 35);
        int searchLeft = width / 3;
        int searchWidth = Math.Min(260, width / 3);
        FillRect(px, stride, width, viewportHeight, searchLeft, 13, searchWidth, 30, 242, 240, 238);
        FillRect(px, stride, width, viewportHeight, width - 110, 15, 76, 26, 224, 128, 28);
        FillRect(px, stride, width, viewportHeight, 0, headerHeight - 1, width, 1, 214, 212, 210);

        DrawScrollbar(px, stride, width, viewportHeight, headerHeight, dynH, scrollbarWidth, scrollProgress, 242, 178);
        return new CapturedImage(new PixelRect(120, 80, width, viewportHeight), width, viewportHeight, stride, px);
    }

    public static CapturedImage CreateChatStreamDocument(int width, int totalHeight, int seed = 1802)
    {
        int stride = width * 4;
        byte[] px = new byte[stride * totalHeight];
        // 大面积浅白背景（模拟微信/飞书聊天主画布）
        FillRect(px, stride, width, totalHeight, 0, 0, width, totalHeight, 248, 248, 248);

        Random rng = new(seed);
        int y = 20;
        int msgIndex = 0;

        while (y < totalHeight - 76)
        {
            if (msgIndex % 4 == 0 && y + 28 < totalHeight)
            {
                // 居中灰色时间戳徽章
                int badgeW = 74 + rng.Next(0, 24);
                int badgeX = (width - badgeW) / 2;
                FillRect(px, stride, width, totalHeight, badgeX, y, badgeW, 18, 226, 226, 226);
                FillRect(px, stride, width, totalHeight, badgeX + 12, y + 6, badgeW - 24, 6, 145, 145, 145);
                y += 32;
            }

            bool isSelf = (msgIndex % 3) == 1;
            int textLines = rng.Next(1, 4);
            int bubbleH = 18 + (textLines * 17);
            int bubbleW = rng.Next(Math.Max(110, width / 4), Math.Max(150, width / 2));
            if (y + bubbleH + 22 > totalHeight)
            {
                break;
            }

            byte avB = (byte)rng.Next(45, 200);
            byte avG = (byte)rng.Next(45, 200);
            byte avR = (byte)rng.Next(45, 200);

            if (!isSelf)
            {
                // 左侧对方头像 + 纯白气泡（浅灰边框 + 深色文字）
                int avatarX = 18;
                int bubbleX = avatarX + 46;
                FillRect(px, stride, width, totalHeight, avatarX, y, 36, 36, avB, avG, avR);
                FillRect(px, stride, width, totalHeight, avatarX + 8, y + 8, 20, 20, 245, 245, 245);

                FillRect(px, stride, width, totalHeight, bubbleX, y, bubbleW, bubbleH, 255, 255, 255);
                DrawRectBorder(px, stride, width, totalHeight, bubbleX, y, bubbleW, bubbleH, 224, 224, 224);
                for (int l = 0; l < textLines; l++)
                {
                    int maxW = l == textLines - 1 ? Math.Max(40, (bubbleW - 24) * 2 / 3) : bubbleW - 24;
                    DrawWordSegments(px, stride, width, totalHeight, bubbleX + 12, y + 10 + (l * 17), maxW, 9, rng, 40, 38, 36);
                }
            }
            else
            {
                // 右侧己方头像 + 淡绿色气泡（#95EC69）
                int avatarX = width - 18 - 14 - 36;
                int bubbleX = avatarX - 10 - bubbleW;
                FillRect(px, stride, width, totalHeight, avatarX, y, 36, 36, avB, avG, avR);
                FillRect(px, stride, width, totalHeight, avatarX + 10, y + 10, 16, 16, 255, 255, 255);

                FillRect(px, stride, width, totalHeight, bubbleX, y, bubbleW, bubbleH, 105, 236, 149);
                for (int l = 0; l < textLines; l++)
                {
                    int maxW = l == textLines - 1 ? Math.Max(40, (bubbleW - 24) * 2 / 3) : bubbleW - 24;
                    DrawWordSegments(px, stride, width, totalHeight, bubbleX + 12, y + 10 + (l * 17), maxW, 9, rng, 28, 36, 26);
                }
            }

            y += bubbleH + rng.Next(24, 42);
            msgIndex++;
        }

        return new CapturedImage(new PixelRect(200, 120, width, totalHeight), width, totalHeight, stride, px);
    }

    public static CapturedImage SliceChatViewport(
        CapturedImage chatDoc,
        int scrollY,
        int viewportHeight,
        int headerHeight,
        int footerHeight,
        int scrollbarWidth,
        double scrollProgress,
        bool showInputCursor)
    {
        int width = chatDoc.Width;
        int stride = width * 4;
        byte[] px = new byte[stride * viewportHeight];
        int dynH = viewportHeight - headerHeight - footerHeight;
        CopyDocumentBand(chatDoc, scrollY, px, stride, headerHeight, dynH);

        // 顶部聊天标题栏
        FillRect(px, stride, width, viewportHeight, 0, 0, width, headerHeight, 240, 240, 240);
        FillRect(px, stride, width, viewportHeight, 20, 16, 140, 18, 36, 36, 36);
        FillRect(px, stride, width, viewportHeight, width - 48, 22, 20, 6, 110, 110, 110);
        FillRect(px, stride, width, viewportHeight, 0, headerHeight - 1, width, 1, 214, 214, 214);

        // 底部输入区 Footer（工具栏 + 大面积纯白输入框 + 发送按钮 + 可选闪烁光标）
        int footerTop = viewportHeight - footerHeight;
        FillRect(px, stride, width, viewportHeight, 0, footerTop, width, footerHeight, 255, 255, 255);
        FillRect(px, stride, width, viewportHeight, 0, footerTop, width, 1, 214, 214, 214);
        for (int i = 0; i < 4; i++)
        {
            FillRect(px, stride, width, viewportHeight, 18 + (i * 30), footerTop + 10, 16, 16, 130, 130, 130);
        }

        FillRect(px, stride, width, viewportHeight, width - 92, viewportHeight - 36, 72, 26, 102, 193, 7);
        if (showInputCursor)
        {
            FillRect(px, stride, width, viewportHeight, 24, footerTop + 42, 2, 18, 25, 25, 25);
        }

        DrawScrollbar(px, stride, width, viewportHeight, headerHeight, dynH, scrollbarWidth, scrollProgress, 242, 196);
        return new CapturedImage(new PixelRect(200, 120, width, viewportHeight), width, viewportHeight, stride, px);
    }

    public static CapturedImage CreateCodeEditorDocument(int width, int totalHeight, int seed = 1803)
    {
        int stride = width * 4;
        byte[] px = new byte[stride * totalHeight];
        // VS Code Dark+ 主背景 #1E1E1E
        FillRect(px, stride, width, totalHeight, 0, 0, width, totalHeight, 30, 30, 30);
        // 左侧行号分隔竖线
        const int gutterWidth = 54;
        FillRect(px, stride, width, totalHeight, gutterWidth, 0, 1, totalHeight, 52, 52, 52);

        Random rng = new(seed);
        const int lineHeight = 20;
        (byte B, byte G, byte R)[] syntaxPalette =
        [
            (214, 156, 86),  // keyword blue
            (120, 145, 206), // string orange
            (254, 220, 156), // identifier cyan
            (176, 201, 78),  // type teal
            (85, 153, 106),  // comment green
            (220, 220, 220)  // plain light gray
        ];

        int lineNo = 1;
        for (int y = 4; y + 14 < totalHeight; y += lineHeight, lineNo++)
        {
            // 左侧唯一行号字形（按行号 bit 编码绘制高对比数字条块，确保每行唯一）
            for (int bit = 0; bit < 9; bit++)
            {
                if (((lineNo >> bit) & 1) != 0)
                {
                    int dx = 10 + (bit * 4);
                    FillRect(px, stride, width, totalHeight, dx, y + 4, 2, 10, 138, 138, 138);
                }
            }

            // 偶发空行模拟真实代码段落
            if (lineNo % 9 == 0)
            {
                continue;
            }

            int indent = (lineNo % 4) * 18;
            int cursorX = gutterWidth + 14 + indent;
            int maxRight = Math.Max(cursorX + 40, width - 36);
            int tokens = rng.Next(2, 7);
            for (int t = 0; t < tokens && cursorX < maxRight; t++)
            {
                int tokW = rng.Next(18, 68);
                int actualW = Math.Min(tokW, maxRight - cursorX);
                (byte b, byte g, byte r) = syntaxPalette[rng.Next(syntaxPalette.Length)];
                FillRect(px, stride, width, totalHeight, cursorX, y + 4, actualW, 10, b, g, r);
                cursorX += tokW + rng.Next(8, 18);
            }
        }

        return new CapturedImage(new PixelRect(80, 60, width, totalHeight), width, totalHeight, stride, px);
    }

    public static CapturedImage SliceCodeEditorViewport(
        CapturedImage codeDoc,
        int scrollY,
        int viewportHeight,
        int headerHeight,
        int footerHeight,
        int scrollbarWidth,
        double scrollProgress,
        bool showBlinkingCursor,
        int cursorX,
        int cursorY)
    {
        int width = codeDoc.Width;
        int stride = width * 4;
        byte[] px = new byte[stride * viewportHeight];
        int dynH = viewportHeight - headerHeight - footerHeight;
        CopyDocumentBand(codeDoc, scrollY, px, stride, headerHeight, dynH);

        // 顶部标签/面包屑固定栏
        if (headerHeight > 0)
        {
            FillRect(px, stride, width, viewportHeight, 0, 0, width, headerHeight, 37, 37, 38);
            FillRect(px, stride, width, viewportHeight, 0, 0, 148, headerHeight, 30, 30, 30);
            FillRect(px, stride, width, viewportHeight, 0, 0, 148, 2, 204, 122, 0);
            FillRect(px, stride, width, viewportHeight, 16, 12, 92, 11, 218, 218, 218);
            FillRect(px, stride, width, viewportHeight, 0, headerHeight - 1, width, 1, 56, 56, 56);
        }

        // 底部蓝色状态栏
        if (footerHeight > 0)
        {
            int footerTop = viewportHeight - footerHeight;
            FillRect(px, stride, width, viewportHeight, 0, footerTop, width, footerHeight, 204, 122, 0);
            FillRect(px, stride, width, viewportHeight, 14, footerTop + 7, 70, 9, 255, 255, 255);
            FillRect(px, stride, width, viewportHeight, width - 110, footerTop + 7, 84, 9, 255, 255, 255);
        }

        // 代码区内闪烁光标
        if (showBlinkingCursor)
        {
            FillRect(px, stride, width, viewportHeight, cursorX, cursorY, 2, 18, 255, 255, 255);
        }

        DrawScrollbar(px, stride, width, viewportHeight, headerHeight, dynH, scrollbarWidth, scrollProgress, 36, 108);
        return new CapturedImage(new PixelRect(80, 60, width, viewportHeight), width, viewportHeight, stride, px);
    }

    private static void CopyDocumentBand(
        CapturedImage doc,
        int scrollY,
        byte[] dst,
        int dstStride,
        int dstTop,
        int rowCount)
    {
        ReadOnlySpan<byte> src = doc.GetPixelBytes();
        for (int r = 0; r < rowCount; r++)
        {
            src.Slice((scrollY + r) * doc.Stride, dstStride)
                .CopyTo(dst.AsSpan((dstTop + r) * dstStride, dstStride));
        }
    }

    private static void DrawScrollbar(
        byte[] px,
        int stride,
        int width,
        int height,
        int trackTop,
        int trackHeight,
        int scrollbarWidth,
        double scrollProgress,
        byte trackGray,
        byte thumbGray)
    {
        if (scrollbarWidth <= 0 || scrollbarWidth >= width)
        {
            return;
        }

        int trackX = width - scrollbarWidth;
        FillRect(px, stride, width, height, trackX, trackTop, scrollbarWidth, trackHeight, trackGray, trackGray, trackGray);
        int thumbH = Math.Max(28, trackHeight / 5);
        int maxOffset = Math.Max(0, trackHeight - thumbH);
        int thumbY = trackTop + (int)Math.Round(Math.Clamp(scrollProgress, 0.0, 1.0) * maxOffset);
        FillRect(px, stride, width, height, trackX + 2, thumbY, Math.Max(2, scrollbarWidth - 4), thumbH, thumbGray, thumbGray, thumbGray);
    }

    private static void DrawWordSegments(
        byte[] px,
        int stride,
        int width,
        int height,
        int startX,
        int y,
        int maxWidth,
        int barHeight,
        Random rng,
        byte b,
        byte g,
        byte r)
    {
        int cursorX = startX;
        int limitX = startX + maxWidth;
        while (cursorX + 10 < limitX)
        {
            int wordW = rng.Next(16, 62);
            int actualW = Math.Min(wordW, limitX - cursorX);
            FillRect(px, stride, width, height, cursorX, y, actualW, barHeight, b, g, r);
            cursorX += wordW + rng.Next(6, 16);
        }
    }

    private static void DrawRectBorder(
        byte[] px,
        int stride,
        int width,
        int height,
        int x,
        int y,
        int w,
        int h,
        byte b,
        byte g,
        byte r)
    {
        FillRect(px, stride, width, height, x, y, w, 1, b, g, r);
        FillRect(px, stride, width, height, x, y + h - 1, w, 1, b, g, r);
        FillRect(px, stride, width, height, x, y, 1, h, b, g, r);
        FillRect(px, stride, width, height, x + w - 1, y, 1, h, b, g, r);
    }

    private static void FillRect(
        byte[] px,
        int stride,
        int imgW,
        int imgH,
        int x,
        int y,
        int w,
        int h,
        byte b,
        byte g,
        byte r)
    {
        int x0 = Math.Clamp(x, 0, imgW);
        int y0 = Math.Clamp(y, 0, imgH);
        int x1 = Math.Clamp(x + w, 0, imgW);
        int y1 = Math.Clamp(y + h, 0, imgH);
        for (int row = y0; row < y1; row++)
        {
            int rowBase = row * stride;
            for (int col = x0; col < x1; col++)
            {
                int idx = rowBase + (col * 4);
                px[idx] = b;
                px[idx + 1] = g;
                px[idx + 2] = r;
                px[idx + 3] = 255;
            }
        }
    }
}
