using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AllLive.UWP.Models;
using Windows.Storage;

namespace AllLive.UWP.Helper
{
    public static class DatabaseHelper
    {
        private static readonly object initializeSync = new object();
        private static Task<LocalDatabaseStore> initialization;

        internal static Task<LocalDatabaseStore> InitializeDatabase()
        {
            // Publish just the task under the lock. A page requesting the store during
            // SQLite open/migration must be able to await it without blocking the UI.
            lock (initializeSync)
            {
                if (initialization == null || initialization.IsFaulted || initialization.IsCanceled)
                {
                    initialization = Task.Run(() =>
                    {
                        var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "alllive.db");
                        return new LocalDatabaseStore(path);
                    });
                }
                return initialization;
            }
        }

        private static LocalDatabaseStore Store => InitializeDatabase().GetAwaiter().GetResult();

        public static void AddFavorite(FavoriteItem item) { Store.AddFavorite(item); }
        public static void UpdateFavoriteSort(long id, int sortOrder) { Store.UpdateFavoriteSort(id, sortOrder); }
        public static long? CheckFavorite(string roomId, string siteName) { return Store.CheckFavorite(roomId, siteName); }
        public static void DeleteFavorite(long id) { Store.DeleteFavorite(id); }
        public static void DeleteFavorite() { Store.DeleteFavorite(); }
        public static async Task<List<FavoriteItem>> GetFavorites()
        {
            var store = await InitializeDatabase().ConfigureAwait(false);
            return await Task.Run(store.GetFavorites).ConfigureAwait(false);
        }

        public static Task ImportFavoritesAsync(IEnumerable<FavoriteItem> items, bool replace = false, bool updateExistingSort = true)
        {
            var snapshot = LocalDatabaseStore.SnapshotFavorites(items);
            return Task.Run(() => Store.ImportFavorites(snapshot, replace, updateExistingSort));
        }

        // Watching a room records now; importing history explicitly preserves its original timestamp.
        public static void AddHistory(HistoryItem item) { Store.AddHistory(item); }
        public static long? CheckHistory(string roomId, string siteName) { return Store.CheckHistory(roomId, siteName); }
        public static void DeleteHistory(long id) { Store.DeleteHistory(id); }
        public static void DeleteHistory() { Store.DeleteHistory(); }
        public static async Task<List<HistoryItem>> GetHistory()
        {
            var store = await InitializeDatabase().ConfigureAwait(false);
            return await Task.Run(store.GetHistory).ConfigureAwait(false);
        }

        public static Task ImportHistoryAsync(IEnumerable<HistoryItem> items, bool replace = false)
        {
            var snapshot = LocalDatabaseStore.SnapshotHistory(items);
            return Task.Run(() => Store.ImportHistory(snapshot, replace));
        }
    }
}
