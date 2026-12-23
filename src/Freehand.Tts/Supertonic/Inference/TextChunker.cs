using System.Text.RegularExpressions;

namespace Supertonic.Tts.Inference;

/// <summary>Splits long text into model-sized chunks (ported from the official example).</summary>
public static class TextChunker
{
    private static readonly Regex ParagraphRegex = new(@"\n\s*\n+", RegexOptions.Compiled);

    private static readonly Regex SentenceRegex = new(
        @"(?<!Mr\.|Mrs\.|Ms\.|Dr\.|Prof\.|Sr\.|Jr\.|Ph\.D\.|etc\.|e\.g\.|i\.e\.|vs\.|Inc\.|Ltd\.|Co\.|Corp\.|St\.|Ave\.|Blvd\.)(?<!\b[A-ZА-ЯЁ]\.)(?<=[.!?])\s+",
        RegexOptions.Compiled);

    // Инициал в конце фрагмента («А.»): после него предложение не режем.
    private static readonly Regex InitialEndRegex = new(@"(?<!\w)\p{Lu}\.$", RegexOptions.Compiled);

    public static List<string> ChunkText(string text, int maxLen = 300)
    {
        var chunks = new List<string>();

        var paragraphs = ParagraphRegex.Split(text.Trim())
            .Select(p => p.Trim())
            .Where(p => !string.IsNullOrEmpty(p))
            .ToList();

        foreach (var paragraph in paragraphs)
        {
            var sentences = new List<string>();
            foreach (var sentence in SentenceRegex.Split(paragraph))
            {
                // Предложение длиннее лимита: по последнему , ; или тире в пределах лимита,
                // иначе по пробелу (не после инициала), иначе жёстко.
                var rest = sentence;
                while (rest.Length > maxLen)
                {
                    int cut = -1;
                    for (int i = maxLen - 1; i > 0; i--)
                    {
                        if ("。！？、，".Contains(rest[i])
                            || ",;—–".Contains(rest[i]) && i + 1 < rest.Length && char.IsWhiteSpace(rest[i + 1]))
                        {
                            cut = i + 1;
                            // После 。！？ закрывающие кавычки и скобки остаются в той же части, если помещаются.
                            while ("。！？".Contains(rest[i]) && cut < maxLen && cut < rest.Length && "」』）】".Contains(rest[cut]))
                            {
                                cut++;
                            }
                            break;
                        }
                    }
                    if (cut < 0)
                    {
                        for (int i = maxLen; i > 0; i--)
                        {
                            if (char.IsWhiteSpace(rest[i]) && !InitialEndRegex.IsMatch(rest[..i]))
                            {
                                cut = i;
                                break;
                            }
                        }
                    }
                    if (cut < 0)
                    {
                        // Жёсткий разрез не делит суррогатную пару.
                        cut = char.IsLowSurrogate(rest[maxLen]) && maxLen > 1 ? maxLen - 1 : maxLen;
                    }

                    sentences.Add(rest[..cut].Trim());
                    rest = rest[cut..].TrimStart();
                }
                sentences.Add(rest);
            }

            string currentChunk = "";

            foreach (var sentence in sentences)
            {
                if (string.IsNullOrEmpty(sentence)) continue;

                if (currentChunk.Length + sentence.Length + 1 <= maxLen)
                {
                    if (!string.IsNullOrEmpty(currentChunk)) currentChunk += " ";
                    currentChunk += sentence;
                }
                else
                {
                    if (!string.IsNullOrEmpty(currentChunk)) chunks.Add(currentChunk.Trim());
                    currentChunk = sentence;
                }
            }

            if (!string.IsNullOrEmpty(currentChunk)) chunks.Add(currentChunk.Trim());
        }

        if (chunks.Count == 0) chunks.Add(text.Trim());
        return chunks;
    }
}
