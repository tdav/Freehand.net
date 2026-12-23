using System.Globalization;
using System.Text.RegularExpressions;
using Humanizer;

namespace Supertonic.Tts.Inference;

/// <summary>Числа, знаки и сокращения русского текста → слова, чтобы модель не получала цифры.</summary>
public static class RussianTextPreparer
{
    private static readonly CultureInfo Ru = new("ru-RU");

    private static readonly string[] Months =
    {
        "января", "февраля", "марта", "апреля", "мая", "июня",
        "июля", "августа", "сентября", "октября", "ноября", "декабря",
    };

    // Один проход: защищённые форматы идут первыми и возвращаются как есть,
    // иначе следующее правило испортило бы то, что обработало предыдущее.
    private static readonly Regex Pattern = new(
        @"(?<keep>https?://\S+|(?<![\w.+-])[\w.+-]{1,64}@[\w-]+(?:\.[\w-]+)+)"
        + @"|(?<keep>(?<!\w)(?:\+\d|8)[ -]?\(?\d{3}\)? ?-?\d{3}[ -]?\d{2}[ -]?\d{2}(?!\d))"
        + @"|(?<keep>[$€]\d+(?:[.,]\d+)+|(?<!\w)\d+(?:,\d+)? ?%-\p{L}+|(?<![\w.,])\d+,000(?!\d)|(?<![\w.])\d{1,3}(?: \d{3})+\.\d+)"
        + @"|(?<dotted>(?<![\w.])\d+(?:\.\d+)+(?:(?<sfx> ?(?:года|г\.))(?!\w)|(?!\w)))"
        + @"|(?<time>(?<![\w:])\d{1,2}:\d{2}(?::\d{2})?(?![\w:]))"
        + @"|(?<keep>(?<!\w)\d+-\p{L}+)"
        + @"|(?<frac>(?<![\w/])\d+/\d+(?![\w/]))"
        + @"|(?<abbr>(?<!\w)т\. ?[едпк]\.)"
        + @"|(?<dm>(?<!\w)(?<dd>\d{1,2}) (?<mon>января|февраля|марта|апреля|мая|июня|июля|августа|сентября|октября|ноября|декабря)(?: (?:(?<dy>1\d{3}|20\d{2}|2100)(?: года| г\.|г\.)|(?<dy>1[7-9]\d{2}|20\d{2}|2100)(?=\z|[,.;:!?)]|[ \t]*[\r\n]|\s+(?:в|во|на|и|по|до|с|к|у|о|а|но|из|от|для|был|была|было|были)(?!\w))))?(?!\w))"
        + @"|(?<year>(?:(?<yp>(?<!\w)[вк]) )?(?<!\w)(?<yr>\d{4})(?: (?<yw>года|году|год)| ?(?<yw>г\.))(?!\w))"
        + @"|(?<no>№ ?(?<nn>\d+)(?!\w))"
        + @"|(?<pcur>(?<pc>[$€])(?<pn>\d+)(?![\w,]))"
        + @"|(?<num>(?:(?<=^|[\s(])(?<neg>[-+]))?(?<![\w.,])(?<int>\d{1,3}(?: \d{3})+|\d+)(?:,(?<fr>\d{1,3}))?(?!\w|,\d)"
        + @"(?:(?<pct> ?%)|(?<deg> ?°[CС])|(?: (?<mult>(?:тыс|млн|млрд)\.?(?!\w)))?(?: ?(?<cur>₽|\$|€|(?:руб|долл)\.?(?!\w)))?))",
        RegexOptions.Compiled);

    public static string Prepare(string text)
    {
        text = text.Replace('\u00A0', ' ').Replace('\u202F', ' ').Replace('\u2009', ' ');
        return Pattern.Replace(text, m =>
        {
            var g = m.Groups;
            string result;
            bool unit = true;

            if (g["keep"].Success)
            {
                return m.Value;
            }
            else if (g["dotted"].Success)
            {
                var parts = (g["sfx"].Success ? m.Value[..^g["sfx"].Length] : m.Value).Split('.');
                if (parts.Length != 3 || parts[2].Length != 4
                    || !int.TryParse(parts[0], out int d) || !int.TryParse(parts[1], out int mo)
                    || !int.TryParse(parts[2], out int y)
                    || mo < 1 || mo > 12 || y < 1 || d < 1 || d > DateTime.DaysInMonth(y, mo))
                {
                    return m.Value;
                }
                result = $"{DayWords(text, m.Index, d)} {Months[mo - 1]} {OrdinalWords(y, "genitive")} года";
            }
            else if (g["time"].Success)
            {
                var parts = m.Value.Split(':');
                if (parts.Length != 2 || !int.TryParse(parts[0], out int h) || !int.TryParse(parts[1], out int min)
                    || h > 23 || min > 59)
                {
                    return m.Value;
                }
                result = $"{((long)h).ToWords(GrammaticalGender.Masculine, Ru)} "
                    + (min == 0 ? "ноль ноль" : (min < 10 ? "ноль " : "") + ((long)min).ToWords(GrammaticalGender.Masculine, Ru));
            }
            else if (g["frac"].Success)
            {
                var parts = m.Value.Split('/');
                if (!int.TryParse(parts[0], out int n) || !int.TryParse(parts[1], out int den)
                    || n < 1 || n >= den || den < 2 || den > 10)
                {
                    return m.Value;
                }
                var ord = den.ToOrdinalWords(GrammaticalGender.Feminine, Ru);
                if (n > 1)
                {
                    ord = ord.EndsWith("ья") ? ord[..^2] + "ьих" : ord[..^2] + "ых";
                }
                result = $"{((long)n).ToWords(GrammaticalGender.Feminine, Ru)} {ord}";
            }
            else if (g["abbr"].Success)
            {
                unit = false;
                result = m.Value.Replace(" ", "").TrimEnd('.') switch
                {
                    "т.е" => "то есть",
                    "т.д" => "так далее",
                    "т.п" => "тому подобное",
                    _ => "так как",
                };
            }
            else if (g["dm"].Success)
            {
                int d = int.Parse(g["dd"].Value);
                if (d < 1 || d > 31)
                {
                    return m.Value;
                }
                result = $"{DayWords(text, m.Index, d)} {g["mon"].Value}"
                    + (g["dy"].Success ? $" {OrdinalWords(int.Parse(g["dy"].Value), "genitive")} года" : "");
            }
            else if (g["year"].Success)
            {
                var yr = g["yr"].Value;
                var word = g["yw"].Value;
                int yearNumber = int.Parse(yr);
                var prefix = g["yp"].Success ? g["yp"].Value + " " : "";
                if (yr[0] == '0')
                {
                    return m.Value;
                }
                // «г.» может быть граммами: годом её считаем только в правдоподобном диапазоне.
                if (word == "г." && (g["yp"].Success ? yearNumber < 1000 : yearNumber < 1700) || word == "г." && yearNumber > 2100)
                {
                    return prefix + ((long)yearNumber).ToWords(GrammaticalGender.Masculine, Ru) + m.Value[(g["yr"].Index - m.Index + 4)..];
                }
                // «в 2000 г.» — предложный падеж, «к 2030 г.» — дательный; «2003 г.» без предлога — родительный.
                var kind = word is "год" ? "nominative"
                    : g["yp"].Value == "к" ? "dative"
                    : word is "году" || g["yp"].Success ? "prepositional"
                    : "genitive";
                var form = kind switch { "nominative" => "год", "genitive" => "года", _ => "году" };
                result = prefix + $"{OrdinalWords(yearNumber, kind)} {form}";
            }
            else if (g["no"].Success)
            {
                if (g["nn"].Value.Length > 15)
                {
                    return m.Value;
                }
                result = "номер " + long.Parse(g["nn"].Value).ToWords(GrammaticalGender.Masculine, Ru);
            }
            else if (g["pcur"].Success)
            {
                if (g["pn"].Value.Length > 15)
                {
                    return m.Value;
                }
                long n = long.Parse(g["pn"].Value);
                result = n.ToWords(GrammaticalGender.Masculine, Ru) + " " + CurrencyWord(g["pc"].Value, n);
            }
            else
            {
                var digits = g["int"].Value.Replace(" ", "");
                if (digits.Length > 15 || (digits.Length > 1 && digits[0] == '0'))
                {
                    return m.Value;
                }

                long n = long.Parse(digits);
                bool hasFrac = g["fr"].Success;
                string frac = g["fr"].Value;
                var cur = g["cur"].Success ? g["cur"].Value.TrimEnd('.') : null;
                var mult = g["mult"].Success ? g["mult"].Value.TrimEnd('.') : null;
                // Копейки/центы — только при ровно двух знаках и без множителя.
                bool money = cur != null && hasFrac && frac.Length == 2 && mult == null;

                var gender = (hasFrac && !money) || mult == "тыс" ? GrammaticalGender.Feminine : GrammaticalGender.Masculine;
                var sb = new System.Text.StringBuilder();
                if (g["neg"].Success)
                {
                    sb.Append(g["neg"].Value == "-" ? "минус " : "плюс ");
                }
                sb.Append(n.ToWords(gender, Ru));

                if (hasFrac && !money)
                {
                    long f = long.Parse(frac);
                    bool one = n % 10 == 1 && n % 100 != 11;
                    var stem = frac.Length switch { 1 => "десят", 2 => "сот", _ => "тысячн" };
                    sb.Append(one ? " целая " : " целых ");
                    sb.Append(f.ToWords(GrammaticalGender.Feminine, Ru));
                    sb.Append(f % 10 == 1 && f % 100 != 11 ? $" {stem}ая" : $" {stem}ых");
                }

                if (g["pct"].Success)
                {
                    sb.Append(' ').Append(hasFrac ? "процента" : Plural(n, "процент", "процента", "процентов"));
                }
                else if (g["deg"].Success)
                {
                    sb.Append(' ').Append(hasFrac ? "градуса" : Plural(n, "градус", "градуса", "градусов")).Append(" Цельсия");
                }
                else
                {
                    if (mult != null)
                    {
                        sb.Append(' ').Append(mult switch
                        {
                            "тыс" => hasFrac ? "тысячи" : Plural(n, "тысяча", "тысячи", "тысяч"),
                            "млн" => hasFrac ? "миллиона" : Plural(n, "миллион", "миллиона", "миллионов"),
                            _ => hasFrac ? "миллиарда" : Plural(n, "миллиард", "миллиарда", "миллиардов"),
                        });
                    }
                    if (cur != null)
                    {
                        // После множителя и после дроби — родительный: «пять тысяч рублей», «три целых пять десятых рубля».
                        sb.Append(' ').Append(mult != null ? CurrencyWord(cur, 5)
                            : hasFrac && !money ? CurrencyWord(cur, 2)
                            : CurrencyWord(cur, n));
                        long kop = money ? long.Parse(frac) : 0;
                        if (kop > 0)
                        {
                            bool cents = cur is "$" or "€" or "долл";
                            sb.Append(' ').Append(kop.ToWords(cents ? GrammaticalGender.Masculine : GrammaticalGender.Feminine, Ru))
                                .Append(' ').Append(cents ? Plural(kop, "цент", "цента", "центов") : Plural(kop, "копейка", "копейки", "копеек"));
                        }
                    }
                }
                result = sb.ToString();
            }

            // Точка сокращения: остаётся в конце текста и перед заглавной буквой.
            // Единица в самом конце точку не оставляет — её добавит TextNormalizer.
            if (m.Value.EndsWith('.'))
            {
                var rest = text.AsSpan(m.Index + m.Length);
                if ((rest.Length == 0 && !unit) || Regex.IsMatch(rest, @"^(?:\s+\p{Lu}|[ \t]*[\r\n])"))
                {
                    result += ".";
                }
            }

            return result;
        });
    }

    private static string Plural(long n, string one, string few, string many)
    {
        return n % 10 == 1 && n % 100 != 11 ? one
            : n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? few : many;
    }

    private static string CurrencyWord(string cur, long n)
    {
        return cur switch
        {
            "$" or "долл" => Plural(n, "доллар", "доллара", "долларов"),
            "€" => "евро",
            _ => Plural(n, "рубль", "рубля", "рублей"),
        };
    }

    // День в дате: «18 декабря» — «восемнадцатого»; после «на», «по», «за» — «восемнадцатое», после «к» — «восемнадцатому».
    private static string DayWords(string text, int index, int day)
    {
        // Хвоста в четыре символа достаточно для предлога; длина не зависит от текста.
        var before = text[Math.Max(0, index - 4)..index];
        var preposition = Regex.Match(before, @"(?<!\w)(на|по|за|к)\s$", RegexOptions.IgnoreCase).Value.TrimEnd().ToLowerInvariant();
        return preposition switch
        {
            "к" => OrdinalWords(day, "dative"),
            "на" or "по" or "за" => day.ToOrdinalWords(GrammaticalGender.Neuter, Ru),
            _ => OrdinalWords(day, "genitive"),
        };
    }

    // Порядковое числительное года: предложный или родительный падеж меняет окончание последнего слова.
    private static string OrdinalWords(int number, string kind)
    {
        var words = number.ToOrdinalWords(GrammaticalGender.Masculine, Ru);
        if (words.StartsWith("одна "))
        {
            words = words[5..];
        }
        var (soft, hard) = kind switch { "genitive" => ("ьего", "ого"), "dative" => ("ьему", "ому"), _ => ("ьем", "ом") };
        return kind == "nominative" ? words
            : words.EndsWith("ий") ? words[..^2] + soft
            : Regex.Replace(words, "(?:ый|ой)$", hard);
    }
}
