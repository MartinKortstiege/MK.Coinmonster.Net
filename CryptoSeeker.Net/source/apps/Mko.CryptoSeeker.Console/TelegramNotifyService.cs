using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.Console
{
    /// <summary>
    /// Provides services for interacting with the Telegram Bot API, specifically for sending and retrieving messages.
    /// This class encapsulates the logic for secure communication with Telegram using a predefined bot token and chat ID.
    /// </summary>
    public class TelegramNotifyService
    {
        private static readonly string botToken = "7333219673:AAECL1nw5buebLM-2dy02MAq_-UZ1ERIUAY";
        private static readonly string chatId = "6134456938";

        static async Task Main(string[] args)
        {
            string message = "Hello from C#!";
            await SendMessageAsync(message);
        }

        /// <summary>
        /// Asynchronously sends a text message to a predefined Telegram chat using the Telegram Bot API.
        /// </summary>
        /// <param name="message">The text content of the message to be sent.</param>
        /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        /// <exception cref="HttpRequestException">Thrown when the HTTP request to the Telegram API fails or the response indicates an error (e.g., non-success status code).</exception>
        public static async Task SendMessageAsync(string message)
        {
            using (HttpClient client = new HttpClient())
            {
                string url = $"https://api.telegram.org/bot{botToken}/sendMessage?chat_id={chatId}&text={Uri.EscapeDataString(message)}";
                HttpResponseMessage response = await client.GetAsync(url);
                response.EnsureSuccessStatusCode();
                string responseBody = await response.Content.ReadAsStringAsync();
                System.Console.WriteLine(responseBody);
            }
        }

        /// <summary>
        /// Asynchronously retrieves updates or messages from the Telegram Bot API for the predefined bot.
        /// This method is intended to fetch new messages or events from the chat.
        /// </summary>
        /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        /// <exception cref="HttpRequestException">Thrown when the HTTP request to the Telegram API fails or the response indicates an error (e.g., non-success status code).</exception>
        public static async Task RetrieveMessagesAsync()
        {
            using (HttpClient client = new HttpClient())
            {
                string url = $"https://api.telegram.org/bot{botToken}/getUpdates?offset={45832731 + 1}";
                HttpResponseMessage response = await client.GetAsync(url);
                response.EnsureSuccessStatusCode();
                string responseBody = await response.Content.ReadAsStringAsync();
                System.Console.WriteLine(responseBody);
            }
        }

    }
}

