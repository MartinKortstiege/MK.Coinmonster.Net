using System.Diagnostics;

namespace Mko.CryptoSeeker.Extensions
{
    /// <summary>
    /// Provides static helper methods for working with enumerations, particularly for localization.
    /// </summary>
    public static class EnumHelper
    {
        /// <summary>
        /// Retrieves all values of a specified enumeration type and their corresponding localized string representations.
        /// This method iterates through all defined members of the enum and uses the provided localizer
        /// to fetch their translated string names based on a predefined naming convention for localization keys.
        /// </summary>
        /// <typeparam name="T">The enumeration type to retrieve values from. Must be a value type (struct).</typeparam>
        /// <param name="l">The string localizer instance used to translate the enum member names into their desired language.</param>
        /// <returns>
        /// An <see cref="IDictionary{TKey, TValue}"/> where the keys are the integer values of the enumeration members
        /// and the values are their localized string representations.
        /// </returns>
        public static IDictionary<int, string> GetEnumValuesTranslated<T>( Microsoft.Extensions.Localization.IStringLocalizer l) where T : struct
        {
            var x = Enum.GetValues(typeof(T)).Cast<T>().ToDictionary(t => (int)(object)t, t => l[$"{typeof(T).Name}.{t.ToString()}.{(int)(object)t:000}"].ToString());
            foreach (var item in x)
            {
                Debug.WriteLine($"{item.Value}");
            }
            return x;

        }

    }
}

