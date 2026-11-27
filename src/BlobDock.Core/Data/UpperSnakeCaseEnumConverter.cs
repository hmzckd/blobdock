using System.Text;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace BlobDock.Core.Data;

public sealed class UpperSnakeCaseEnumConverter<TEnum>() : ValueConverter<TEnum, string>(
    value => ToText(value),
    text => FromText(text))
    where TEnum : struct, Enum
{
    private static readonly Dictionary<TEnum, string> Texts =
        Enum.GetValues<TEnum>().ToDictionary(value => value, value => ToUpperSnakeCase(value.ToString()));

    private static readonly Dictionary<string, TEnum> Values =
        Texts.ToDictionary(pair => pair.Value, pair => pair.Key);

    private static string ToText(TEnum value) => Texts[value];

    private static TEnum FromText(string text) => Values[text];

    private static string ToUpperSnakeCase(string name)
    {
        var builder = new StringBuilder();
        foreach (var character in name)
        {
            if (char.IsUpper(character) && builder.Length > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToUpperInvariant(character));
        }

        return builder.ToString();
    }
}
