using System.Net.Http.Headers;

namespace Mko.CryptoSeeker.Extensions
{
    /// <summary>
    /// Provides extension methods for <see cref="System.Collections.Generic.Dictionary{TKey, TValue}"/> objects.
    /// These methods enhance the functionality of dictionaries, providing common operations
    /// such as upserting values in a concise manner.
    /// </summary>
    public static class Dictionary
    {
        /// <summary>
        /// Adds a new key-value pair to the dictionary, or updates the value of an existing key.
        /// If the provided value is <c>null</c>, the key-value pair is removed from the dictionary if it exists.
        /// </summary>
        /// <typeparam name="Tk">The type of the keys in the dictionary.</typeparam>
        /// <typeparam name="Tv">The type of the values in the dictionary.</typeparam>
        /// <param name="dict">The dictionary to which the operation applies. This parameter is an extension method target.</param>
        /// <param name="key">The key of the element to add or update.</param>
        /// <param name="value">The new value for the key. If this is <c>null</c>, the key-value pair will be removed if it exists.</param>
        /// <exception cref="System.InvalidCastException">
        /// Thrown when <paramref name="value"/> is not <c>null</c> and cannot be cast to type <typeparamref name="Tv"/>.
        /// </exception>
        public static void UpsertValue<Tk, Tv>(this Dictionary<Tk, Tv> dict, Tk key, object value)
        {
            if (value == null)
            {
                if (dict.ContainsKey(key))
                {
                    dict.Remove(key);
                }
                return;
            }
            if (dict.ContainsKey(key))
            {
                dict[key] = (Tv)value;
                return;
            }
            dict.Add(key, (Tv)value);
        }

       

    }
}

