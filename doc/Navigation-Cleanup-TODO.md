# Navigation cleanup TODO

The items below were hidden from navigation (not deleted) on request. Before removing them for real,
confirm each is genuinely unused elsewhere (deep links, other pages linking in, tests) - then delete both
the UI page(s) and, if nothing else uses them, the backing server-side controller/endpoints.

## Hidden from the left nav menu (`CryptoManager.Net.UI/Layout/NavMenu.razor`)

- **Dashboard** (old generic one, route `/`) - `CryptoManager.Net.UI/Pages/Home.razor`. Now just a redirect
  to `/futures/dashboard` (the new landing page) rather than deleted, so "/" keeps working for bookmarks and
  the several `NavigateTo("/")` call sites (Register.razor, ConfirmEmailPage.razor, ResetPasswordPage.razor).
  If removed for real, either repoint those call sites directly to `/futures/dashboard` or keep this redirect.
- **QuickView** (route `/Quick`) - `CryptoManager.Net.UI/Pages/Quick.razor`. Server-side:
  `CryptoManager.Net.Server/CryptoManager.Net/Controllers/QuickViewController.cs`.
- **Trading** (whole tree: Assets/Symbols/Exchanges) -
  `CryptoManager.Net.UI/Pages/AssetsPage.razor` + `AssetPage.razor`,
  `CryptoManager.Net.UI/Pages/SymbolsPage.razor` + `SymbolPage.razor`,
  `CryptoManager.Net.UI/Pages/ExchangesPage.razor` + `ExchangePage.razor`. Server-side:
  `AssetsController.cs`, `SymbolsController.cs`, `ExchangesController.cs`.

## Hidden from the user menu (`CryptoManager.Net.UI/Layout/MainLayout.razor`)

- **Open Orders** (route `Orders/Open`) - `CryptoManager.Net.UI/Pages/OpenOrdersPage.razor`.
- **Closed Orders** (route `Orders/Closed`) - `CryptoManager.Net.UI/Pages/ClosedOrdersPage.razor`.
- Both backed by `CryptoManager.Net.Server/CryptoManager.Net/Controllers/OrdersController.cs` - check whether
  anything else (e.g. the Home.razor widgets above, if those are also removed) still calls into it before
  deleting the controller itself.
