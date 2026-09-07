using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using static System.Runtime.InteropServices.JavaScript.JSType;



namespace Mko.Cryptoseeker.Services.RepositoryService
{
    public class RepositoryService : IRepositoryService
    {
        AppConfiguration AppConfig { get; set; }
        public RepositoryService(AppConfiguration appConfig)
        {
            AppConfig = appConfig;
        }
        public async Task<T> LoadAsync<T>(string fileName)
        {
            return Load<T>(fileName);
        }

        public async Task<T> Execute<T>(RepostitoryMessage<T> message)
        {
            string fileName = GetFileName<T>(message);
            switch (message.ActionType)
            {
                case ActionTypeEnum.Load:
                    return (T)Load<T>(fileName);
                case ActionTypeEnum.Save:
                    Save<T>(message.Data, fileName);
                    return default(T); //todo return Message
                default:
                    break;
            }
            return default(T);
        }


        //public async Task<string> SaveAsync<T>(T data, string fileName)
        //{
        //    return Save(data, fileName);
        //}



        //public async Task<string> SaveAsync<T>(RepostitoryMessage<T> message)
        //{
        //    string fileName = GetFileName<T>(message);
        //    return Save(message.Data, fileName);
        //}



        private T Load<T>(string fileName)
        {
            Debug.WriteLine($"Load {fileName}");
            string filePath = GetFilePath(fileName);
            if (!File.Exists(filePath))
            {
                return default(T);
            }
            using (StreamReader file = File.OpenText(filePath))
            {
                var json = file.ReadToEnd();
                var data = JsonSerializer.Deserialize<T>(json);
                return data == null ? default(T) : data;
            }
        }

        private void Save<T>(T data, string fileName)
        {
            string filePath = GetFilePath(fileName);
            var file = new FileInfo(filePath);
            if (!Directory.Exists(file.DirectoryName))
            {
                Directory.CreateDirectory(file.DirectoryName);
            }
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
            var jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true
            };

            var json = JsonSerializer.Serialize(data, jsonOptions);
            File.WriteAllText(filePath, json);
        }

        private string GetFileName<T>(RepostitoryMessage<T> message)
        {

            switch (message.DataType)
            {
                case DataTypeEnum.Candle:
                    return GetFileNameCandle(message.Params);
                case DataTypeEnum.Balance:
                    return GetFileNameBalance(message.Params);

                default:
                    return GetFileNameDefault(message.Params);
            }
            throw new NotImplementedException();
        }

        private string GetFileNameBalance(Dictionary<string, object> @params)
        {
            var filePath = @$"Balance\Balances.json";
            return filePath;
        }

        private string GetFileNameCandle(Dictionary<string, object> fileParams)
        {
            var filePath = @$"Candle\{fileParams.GetValueOrDefault("Symbol", "")}_{fileParams.GetValueOrDefault("TimeSpan", "").ToString().Replace(":", "_")}.json";
            return filePath;
        }

        private string GetFileNameDefault(Dictionary<string, object> fileParams)
        {
            var sb = new StringBuilder();
            foreach (var item in fileParams)
            {
                if (sb.Length > 0)
                {
                    sb.Append("_");
                }
                sb.Append(item.Value);
            }
            sb.Append(".json");
            return sb.ToString();
        }

        private string GetFilePath(string fileName)
        {
            var filePath = Path.Combine(AppConfig.DataPath, @$"{fileName}");
            return filePath;
        }

        public async Task<bool> FileExistsAsync(string fileName)
        {
            var fileExists = false;
            string filePath = GetFilePath(fileName);
            if (File.Exists(filePath))
            {
                fileExists = true;
            }
            return fileExists;
        }
    }
}
