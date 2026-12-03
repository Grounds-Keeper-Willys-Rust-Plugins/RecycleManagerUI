using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Recycle Manager UI", "Lucien Murray-Pitts", "0.4.0")]
    [Description("Full-screen admin UI for editing Recycle Manager's configuration, including output overrides")]
    internal class RecycleManagerUI : RustPlugin
    {
        [PluginReference]
        private Plugin RecycleManager, ServerMenuSuite;

        #region Constants

        private const string PermissionAdmin = "recyclemanager.admin";
        private const string TargetPluginName = "RecycleManager";
        private const string TargetConfigName = "RecycleManager.json";

        private const string UiRoot = "RMUI.Root";
        // Holds the cursor for as long as the UI is open, so redraws never leave a moment without one
        // (that gap makes the client re-centre the pointer on every click).
        private const string UiCursor = "RMUI.Cursor";
        private const string UiPicker = "RMUI.Picker";
        private const string UiEditor = "RMUI.Editor";

        private const int ScrapItemId = -932201673;
        private const float ClassicRecycleEfficiency = 0.5f;
        private const int MaxOutputProducts = 6;

        // Config section keys, spelled exactly as RecycleManager writes them.
        private const string SecEditUi = "Edit UI";
        private const string SecSpeed = "Custom recycle speed";
        private const string SecEfficiency = "Custom recycle efficiency";
        private const string SecRestricted = "Restricted input items";
        private const string SecMaxItems = "Max items in stack per recycle (% of max stack size)";
        private const string SecOutputMult = "Output multipliers";
        private const string SecOverride = "Override output";
        private const string SecStages = "Custom settings by grid stage";
        private const string SecBanner = "Rates banner on the recycler screen";

        private const string KeyStageNumber = "Grid stage";
        private const string KeyStageCanRun = "Can run";
        private const string KeyStageTime = "Time (seconds)";
        private const string KeyStageEfficiency = "Efficiency";
        private const int StageCount = 5;
        private static readonly string[] StageTypes = { "Yellow", "Green", "Red" };

        private const string KeyOverrideShortName = "Override output by input item short name";
        private const string KeyOverrideSkinId = "Override output by input item skin ID";
        private const string KeyOverrideDisplayName = "Override output by input item display name (custom items)";

        private const string KeyRestrictShortName = "Item short names";
        private const string KeyRestrictSkinId = "Item skin IDs";
        private const string KeyRestrictDisplayName = "Item display names (custom items)";

        private const string KeyIngShortName = "Item short name";
        private const string KeyIngSkinId = "Item skin ID";
        private const string KeyIngDisplayName = "Display name";
        private const string KeyIngAmount = "Amount";

        private const string KeySpeedByShortName = "Recycle time multiplier by item short name (item: multiplier)";
        private const string KeySpeedByPermission = "Recycle time multiplier by permission";
        private const string KeyStackByShortName = "Percent by input item short name";
        private const string KeyOutMultByShortName = "Multiplier by output item short name";

        #endregion

        #region Palette and layout

        private const string ColWindow = "0.115 0.125 0.135 0.985";
        private const string ColBar = "0.165 0.180 0.195 1";
        private const string ColPanel = "0.145 0.155 0.168 1";
        private const string ColCard = "0.205 0.220 0.235 1";
        private const string ColCardAlt = "0.245 0.262 0.280 1";
        private const string ColField = "0.085 0.092 0.100 1";
        private const string ColAccent = "0.278 0.529 0.757 1";
        private const string ColAccentDim = "0.278 0.529 0.757 0.35";
        private const string ColGreen = "0.353 0.545 0.278 1";
        private const string ColRed = "0.686 0.278 0.220 1";
        private const string ColAmber = "0.760 0.560 0.200 1";
        private const string ColNeutral = "0.310 0.330 0.350 1";
        private const string ColText = "0.870 0.880 0.890 1";
        private const string ColTextDim = "0.560 0.585 0.610 1";
        private const string ColShade = "0 0 0 0.72";
        private const string ColClear = "0 0 0 0";

        private const float WinW = 1100f;
        private const float WinH = 640f;
        private const float TitleH = 40f;
        private const float TabH = 34f;
        private const float FootH = 44f;
        private const float Pad = 12f;

        private static float ContentW => WinW - Pad * 2f;
        private static float ContentY => FootH + 8f;
        private static float ContentH => WinH - TitleH - TabH - FootH - 16f;

        // Overrides grid.
        private const int GridCols = 10;
        private const int GridRows = 4;
        private const float CardW = 100f;
        private const float CardH = 94f;
        private const float CardGapX = 8f;
        private const float CardGapY = 8f;
        private static int GridPageSize => GridCols * GridRows;

        // Item picker grid.
        private const int PickCols = 10;
        private const int PickRows = 4;
        private const float PickW = 84f;
        private const float PickH = 84f;
        private static int PickPageSize => PickCols * PickRows;

        #endregion

        #region State

        private enum Tab { General, Overrides, Speed, Efficiency, Stages, Multipliers }

        private enum KeyType { Item, Skin, DisplayName }

        private enum OutputMode { NotRecyclable, DefaultOutput, CustomOutput }

        private enum OverrideFilter { All, NotRecyclable, DefaultOutput, CustomOutput }

        private enum PickTarget
        {
            None, NewEntryItem, EntryItem, AddProduct, ReplaceProduct, MapEntry,
            // Two-step targets: pick an item, then pick one of that item's skins.
            EntrySkin, ProductSkin,
        }

        private class OutProduct
        {
            public string ShortName = "";
            public ulong SkinId;
            public string DisplayName = "";
            public float Amount;

            public OutProduct Clone() => new OutProduct
            {
                ShortName = ShortName,
                SkinId = SkinId,
                DisplayName = DisplayName,
                Amount = Amount,
            };
        }

        // One row of the Overrides list. A row exists if the item is restricted, or has an
        // output override, or both.
        private class OverrideRow
        {
            public KeyType KeyType;
            public string Key = "";
            public OutputMode Mode;
            public int ProductCount;
            public ItemDefinition Definition;
            public string Label = "";
            public ulong SkinId;
            public string SkinTitle = "";
        }

        private class EntryEdit
        {
            public bool IsNew;
            public KeyType OriginalKeyType;
            public string OriginalKey = "";

            public KeyType KeyType = KeyType.Item;
            public string ShortName = "";
            public ulong SkinId;
            public string DisplayName = "";
            public OutputMode Mode = OutputMode.CustomOutput;
            public List<OutProduct> Products = new List<OutProduct>();
            public string Error = "";
        }

        private class PickerState
        {
            public PickTarget Target = PickTarget.None;
            public string Search = "";
            public int Page;
            public bool RecyclableOnly;
            public int ProductIndex = -1;
            public string MapId = "";

            // Skin browser, step two. Null while the item grid is showing.
            public string SkinItem;
            public string SkinSearch = "";
            public int SkinPage;
            public bool SkinnableOnly = true;

            public bool IsSkinBrowse => Target == PickTarget.EntrySkin || Target == PickTarget.ProductSkin;
        }

        private class UiState
        {
            public Tab Tab = Tab.General;
            public JObject Config;
            public bool Dirty;
            public DateTime DiskStamp;
            public bool ConflictArmed;
            public string Status = "";
            public string StatusColor = ColTextDim;

            public OverrideFilter Filter = OverrideFilter.All;
            public string Search = "";
            public int Page;

            public EntryEdit Edit;
            public PickerState Picker;

            public string MapPage = "";
            public Dictionary<string, int> MapPages = new Dictionary<string, int>();
        }

        private readonly Dictionary<ulong, UiState> _states = new Dictionary<ulong, UiState>();
        private List<ItemDefinition> _catalog = new List<ItemDefinition>();
        private readonly Dictionary<string, ItemDefinition> _byShortName =
            new Dictionary<string, ItemDefinition>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Lifecycle

        protected override void LoadDefaultConfig() { }

        private void Init()
        {
            // Recycle Manager owns this permission. Register it only if that plugin is absent,
            // so an admin can still be granted access when it fails to load.
            if (!permission.PermissionExists(PermissionAdmin))
            {
                permission.RegisterPermission(PermissionAdmin, this);
            }
        }

        private void OnServerInitialized()
        {
            RegisterWithServerMenu();
            BuildCatalog();

            LoadSkinStore();
            BuildLocalSkinIndex();
            PrimeSkinsFromConfig();
        }

        // ServerMenu suite integration: a button on its Admin page opens this editor.
        private void OnServerMenuReady(Plugin suite) => RegisterWithServerMenu();

        private void RegisterWithServerMenu() =>
            ServerMenuSuite?.Call("RegisterAdminTool", this, Name, "Recycle Manager", PermissionAdmin, "recyclemanagerui open");

        private void Unload()
        {
            _unloaded = true;
            ServerMenuSuite?.Call("UnregisterAdminTool", Name);
            SaveSkinStore();
            foreach (var player in BasePlayer.activePlayerList)
            {
                CuiHelper.DestroyUi(player, UiRoot);
                CuiHelper.DestroyUi(player, UiCursor);
            }

            _states.Clear();
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            _states.Remove(player.userID);
        }

        private void BuildCatalog()
        {
            var definitions = ItemManager.GetItemDefinitions();
            _catalog = definitions
                .Where(d => d != null && !string.IsNullOrEmpty(d.shortname))
                .OrderBy(d => DisplayNameOf(d), StringComparer.OrdinalIgnoreCase)
                .ToList();

            _byShortName.Clear();
            foreach (var definition in _catalog)
            {
                _byShortName[definition.shortname] = definition;
            }

            Puts($"Item catalog built: {_catalog.Count} definitions");
        }

        private static string DisplayNameOf(ItemDefinition definition)
        {
            if (definition == null)
                return "";

            var translated = definition.displayName?.english;
            return string.IsNullOrEmpty(translated) ? definition.shortname : translated;
        }

        private ItemDefinition FindDefinition(string shortName)
        {
            if (string.IsNullOrEmpty(shortName))
                return null;

            return _byShortName.TryGetValue(shortName, out var definition) ? definition : null;
        }

        #endregion

        #region Skin resolver

        // A skin-ID override in RecycleManager's config is nothing but a number, so a skin card
        // used to render as "?" with the raw id underneath. Resolving that number back to a real
        // item costs one lookup, from the cheapest source that answers:
        //
        //   1. Steamworks inventory definitions - every approved skin the server already knows,
        //      keyed "workshopid" -> "itemshortname". Free and local.
        //   2. ItemSkinDirectory, the older in-game skin table. Same idea, different table.
        //   3. Steam's public GetPublishedFileDetails endpoint (no API key). A Workshop skin
        //      submission carries its target item's exact English display name as a tag - the
        //      same trick RepairBenchSkins.cs uses - and the response also carries the skin's
        //      title and a preview image URL, which is what fills the icon slot.
        //
        // Web answers are cached in oxide/data/RecycleManagerUI/skins.json and preview images as
        // files beside it. An image is (re)published into FileStorage on first use rather than
        // caching its CRC, because CommunityEntity's network id changes on every restart and a
        // stale CRC renders as nothing at all.

        private const string SkinDataFile = "RecycleManagerUI/skins";
        private const int SkinRetryHours = 6;
        private const int SkinMaxImageBytes = 3145728;

        private class SkinInfo
        {
            [JsonProperty("Item short name")] public string ShortName = "";
            [JsonProperty("Item display name")] public string ItemName = "";
            [JsonProperty("Skin name")] public string Title = "";
            [JsonProperty("Preview URL")] public string PreviewUrl = "";
            [JsonProperty("Preview cached")] public bool HasImage;
            [JsonProperty("Source")] public string Source = "";
            [JsonProperty("Lookup failed")] public bool Failed;
            [JsonProperty("Note")] public string Note = "";
            [JsonProperty("Checked (unix)")] public long Checked;

            [JsonIgnore] public bool HasItem => !string.IsNullOrEmpty(ShortName);
        }

        private class SkinStore
        {
            [JsonProperty("Skins by ID")]
            public Dictionary<string, SkinInfo> Skins = new Dictionary<string, SkinInfo>();
        }

        private SkinStore _skinStore = new SkinStore();

        // Built once from the game's own tables. Never persisted - a Rust update that adds skins
        // should be picked up without an admin having to clear a cache file.
        private readonly Dictionary<ulong, SkinInfo> _localSkins = new Dictionary<ulong, SkinInfo>();

        /// <summary>One skin an item can wear, as offered by the skin browser.</summary>
        private class SkinChoice
        {
            public ulong SkinId;
            public string Name = "";
        }

        // The same table as _localSkins, read the other way round: item short name -> its skins.
        private readonly Dictionary<string, List<SkinChoice>> _skinsByItem =
            new Dictionary<string, List<SkinChoice>>(StringComparer.OrdinalIgnoreCase);

        // Skin ids with a web lookup or an image download in flight.
        private readonly HashSet<ulong> _skinPending = new HashSet<ulong>();

        // skin id -> FileStorage CRC under the CURRENT CommunityEntity, published on demand.
        private readonly Dictionary<ulong, string> _skinPng = new Dictionary<ulong, string>();

        private bool _skinRedrawQueued;

        // A preview download runs on ServerMgr's coroutine runner, which outlives an unload. The
        // flag stops a landing download from writing files or logging through a dead plugin.
        private bool _unloaded;

        private string SkinImageDir =>
            Path.Combine(Interface.Oxide.DataDirectory, "RecycleManagerUI", "skinimages");

        private string SkinImagePath(ulong skinId) =>
            Path.Combine(SkinImageDir, skinId.ToString(CultureInfo.InvariantCulture) + ".png");

        private static long NowUnix() => (long)DateTime.UtcNow.Subtract(new DateTime(1970, 1, 1)).TotalSeconds;

        private void LoadSkinStore()
        {
            try
            {
                _skinStore = Interface.Oxide.DataFileSystem.ReadObject<SkinStore>(SkinDataFile) ?? new SkinStore();
            }
            catch (Exception e)
            {
                PrintWarning($"Skin cache unreadable, starting a fresh one: {e.Message}");
                _skinStore = new SkinStore();
            }

            if (_skinStore.Skins == null)
                _skinStore.Skins = new Dictionary<string, SkinInfo>();
        }

        private void SaveSkinStore()
        {
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(SkinDataFile, _skinStore);
            }
            catch (Exception e)
            {
                PrintWarning($"Could not write the skin cache: {e.Message}");
            }
        }

        /// <summary>
        /// Reads the two in-game skin tables. Both give a base item for free, which covers every
        /// approved store skin without a single web request.
        /// </summary>
        private void BuildLocalSkinIndex()
        {
            _localSkins.Clear();
            _skinsByItem.Clear();

            try
            {
                var definitions = Steamworks.SteamInventory.Definitions;
                if (definitions != null)
                {
                    foreach (var definition in definitions)
                    {
                        if (!ulong.TryParse(definition.GetProperty("workshopid"), out var workshopId) || workshopId == 0)
                            continue;

                        var shortName = definition.GetProperty("itemshortname");
                        if (string.IsNullOrEmpty(shortName))
                            continue;

                        _localSkins[workshopId] = MakeLocalSkin(shortName, definition.Name, "steam inventory");
                        AddSkinChoice(shortName, workshopId, definition.Name);
                    }
                }
            }
            catch (Exception e)
            {
                PrintWarning($"Steam inventory skin table unavailable: {e.Message}");
            }

            try
            {
                var skins = ItemSkinDirectory.Instance?.skins;
                if (skins != null)
                {
                    foreach (var skin in skins)
                    {
                        long id = skin.id;
                        if (id <= 0 || skin.invItem == null || string.IsNullOrEmpty(skin.invItem.itemname))
                            continue;

                        var key = (ulong)id;

                        // isSkin separates a wearable skin from the directory's other entries
                        // (currency, containers), which must never reach the browser.
                        if (skin.isSkin)
                            AddSkinChoice(skin.invItem.itemname, key, skin.name);

                        if (_localSkins.ContainsKey(key))
                            continue;

                        _localSkins[key] = MakeLocalSkin(skin.invItem.itemname, skin.name, "skin directory");
                    }
                }
            }
            catch (Exception e)
            {
                PrintWarning($"ItemSkinDirectory unavailable: {e.Message}");
            }

            foreach (var list in _skinsByItem.Values)
            {
                list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            }

            Puts($"Local skin index built: {_localSkins.Count} skins resolve without a web lookup, "
                 + $"{_skinsByItem.Count} items have skins to browse");
        }

        private void AddSkinChoice(string shortName, ulong skinId, string name)
        {
            if (string.IsNullOrEmpty(shortName) || skinId == 0)
                return;

            if (!_skinsByItem.TryGetValue(shortName, out var list))
            {
                list = new List<SkinChoice>();
                _skinsByItem[shortName] = list;
            }

            // Both tables describe the same approved skins, so the second pass is mostly repeats.
            if (list.Any(choice => choice.SkinId == skinId))
                return;

            var definition = FindDefinition(shortName);
            list.Add(new SkinChoice
            {
                SkinId = skinId,
                Name = string.IsNullOrEmpty(name)
                    ? (definition != null ? DisplayNameOf(definition) : shortName) + " skin"
                    : name,
            });
        }

        private List<SkinChoice> SkinsForItem(string shortName)
        {
            if (!string.IsNullOrEmpty(shortName) && _skinsByItem.TryGetValue(shortName, out var list))
                return list;

            return new List<SkinChoice>();
        }

        private bool ItemHasSkins(ItemDefinition definition)
        {
            return definition != null && _skinsByItem.ContainsKey(definition.shortname);
        }

        private SkinInfo MakeLocalSkin(string shortName, string title, string source)
        {
            var definition = FindDefinition(shortName);
            return new SkinInfo
            {
                ShortName = shortName,
                ItemName = definition != null ? DisplayNameOf(definition) : shortName,
                Title = title ?? "",
                Source = source,
            };
        }

        /// <summary>
        /// What is known about a skin id right now. Never blocks: an unknown id starts a lookup
        /// and returns null, and the window is redrawn when the answer lands.
        /// </summary>
        private SkinInfo GetSkin(ulong skinId, bool request = true)
        {
            if (skinId == 0)
                return null;

            var key = skinId.ToString(CultureInfo.InvariantCulture);
            SkinInfo cached;
            var hasCached = _skinStore.Skins.TryGetValue(key, out cached);

            if (request)
            {
                // The Workshop answer is the richer one - it carries the skin's own name and its
                // preview art - so it is asked for once even when the local tables already named
                // the item. A failed lookup is worth retrying eventually (Steam times out, items
                // get re-approved) but not on every redraw.
                if (!hasCached)
                    RequestSkin(skinId);
                else if (cached.Failed && NowUnix() - cached.Checked > SkinRetryHours * 3600)
                    RequestSkin(skinId);
            }

            if (hasCached && !cached.Failed && cached.HasItem)
                return cached;

            if (_localSkins.TryGetValue(skinId, out var local))
                return local;

            return hasCached ? cached : null;
        }

        private bool SkinPending(ulong skinId) => _skinPending.Contains(skinId);

        /// <summary>
        /// Server-console probe: what did this plugin work out about a skin id, and from where.
        /// "recyclemanagerui.skin 3578397600 force" throws away the cached answer and re-asks Steam.
        /// </summary>
        [ConsoleCommand("recyclemanagerui.skin")]
        private void ConsoleSkinProbe(ConsoleSystem.Arg arg)
        {
            if (arg?.Player() != null && !HasAccess(arg.Player()))
                return;

            var query = arg?.GetString(0);

            // A short name instead of an id reports what the browser would offer for that item.
            if (!string.IsNullOrEmpty(query) && !ulong.TryParse(query, out _))
            {
                ReportItemSkins(arg, query);
                return;
            }

            if (!ulong.TryParse(query, out var skinId) || skinId == 0)
            {
                arg?.ReplyWith("usage: recyclemanagerui.skin <skin id> [force] | <item short name> | top");
                return;
            }

            if (string.Equals(arg.GetString(1), "force", StringComparison.OrdinalIgnoreCase))
                RefreshSkin(skinId);

            var info = GetSkin(skinId);
            var png = SkinPng(skinId);

            var report = info == null
                ? $"{skinId}: {(SkinPending(skinId) ? "lookup in flight" : "unknown")}"
                : $"{skinId}: item={(info.HasItem ? info.ItemName + " (" + info.ShortName + ")" : "unresolved")}"
                  + $" skin=\"{info.Title}\" source={info.Source}"
                  + $" preview={(png != null ? "cached crc " + png : (string.IsNullOrEmpty(info.PreviewUrl) ? "none" : "pending"))}"
                  + (string.IsNullOrEmpty(info.Note) ? "" : $" note={info.Note}");

            Respond(arg, report);
        }

        private void ReportItemSkins(ConsoleSystem.Arg arg, string query)
        {
            if (string.Equals(query, "top", StringComparison.OrdinalIgnoreCase))
            {
                var top = _skinsByItem
                    .OrderByDescending(pair => pair.Value.Count)
                    .Take(15)
                    .Select(pair => $"{pair.Key}={pair.Value.Count}");

                Respond(arg, $"{_skinsByItem.Count} skinnable items. Most skins: {string.Join(", ", top)}");
                return;
            }

            var definition = FindDefinition(query);
            if (definition == null)
            {
                Respond(arg, $"No item short name '{query}'.");
                return;
            }

            var skins = SkinsForItem(definition.shortname);
            var sample = string.Join(", ", skins.Take(5).Select(choice => $"{choice.SkinId} \"{choice.Name}\""));

            Respond(arg, $"{definition.shortname}: {skins.Count} skin{(skins.Count == 1 ? "" : "s")}"
                         + (skins.Count == 0 ? "" : $" - first: {sample}"));
        }

        private void Respond(ConsoleSystem.Arg arg, string text)
        {
            if (arg?.Player() != null)
                arg.ReplyWith(text);
            else
                Puts(text);
        }

        /// <summary>
        /// Resolves every skin already configured, at load rather than on first open, so an admin
        /// opening the Overrides tab sees finished cards instead of a grid of spinners.
        /// </summary>
        private void PrimeSkinsFromConfig()
        {
            string error;
            var config = ReadTargetConfig(out error);
            if (config == null)
                return;

            var keys = new HashSet<string>(StringComparer.Ordinal);

            foreach (var token in RestrictList(config, KeyType.Skin))
                keys.Add(token.ToString());

            foreach (var property in OverrideMap(config, KeyType.Skin).Properties())
                keys.Add(property.Name);

            foreach (var key in keys)
            {
                if (ulong.TryParse(key, out var skinId))
                    GetSkin(skinId);
            }
        }

        /// <summary>
        /// Forces a fresh Steam lookup, discarding whatever is cached. Reaches past the local
        /// tables too, so an admin can pull a skin's real Workshop art for an item the server
        /// already knew about.
        /// </summary>
        private void RefreshSkin(ulong skinId)
        {
            _skinStore.Skins.Remove(skinId.ToString(CultureInfo.InvariantCulture));

            // Drop the published blob too, or the replacement art leaves the old one orphaned in
            // FileStorage under CommunityEntity for the rest of the wipe.
            if (_skinPng.TryGetValue(skinId, out var crc)
                && uint.TryParse(crc, out var crcValue)
                && CommunityEntity.ServerInstance != null)
            {
                try
                {
                    FileStorage.server.Remove(CommunityEntity.ServerInstance.net.ID, crcValue);   // stored by CRC: part = crc
                }
                catch (Exception e)
                {
                    PrintWarning($"Could not drop the published preview for skin {skinId}: {e.Message}");
                }
            }

            _skinPng.Remove(skinId);

            try
            {
                var path = SkinImagePath(skinId);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception e)
            {
                PrintWarning($"Could not drop the cached preview for skin {skinId}: {e.Message}");
            }

            RequestSkin(skinId);
        }

        private void RequestSkin(ulong skinId)
        {
            if (skinId == 0 || !_skinPending.Add(skinId))
                return;

            var body = $"itemcount=1&publishedfileids[0]={skinId}";
            var headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" };

            webrequest.Enqueue("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", body,
                (code, response) => OnSkinResponse(skinId, code, response),
                this, Oxide.Core.Libraries.RequestMethod.POST, headers, 10f);
        }

        private void OnSkinResponse(ulong skinId, int code, string response)
        {
            _skinPending.Remove(skinId);

            if (_unloaded)
                return;

            var info = new SkinInfo { Source = "workshop", Checked = NowUnix() };

            if (code != 200 || string.IsNullOrEmpty(response))
            {
                info.Failed = true;
                info.Note = "Steam lookup failed (HTTP " + code + ")";
                StoreSkin(skinId, info);
                return;
            }

            try
            {
                var entry = (JObject.Parse(response)["response"]?["publishedfiledetails"] as JArray)?.FirstOrDefault();

                if (entry == null || (int?)entry["result"] != 1)
                {
                    info.Failed = true;
                    info.Note = "Not found on the Steam Workshop";
                }
                else if ((int?)entry["banned"] == 1)
                {
                    info.Failed = true;
                    info.Note = "Banned or removed from the Workshop";
                    info.Title = (string)entry["title"] ?? "";
                }
                else
                {
                    info.Title = (string)entry["title"] ?? "";
                    info.PreviewUrl = (string)entry["preview_url"] ?? "";

                    // Workshop submissions self-tag with the target item's exact English display
                    // name ("Sheet Metal Door"), which is the only mapping Steam exposes.
                    var tags = (entry["tags"] as JArray)?.Select(t => (string)t["tag"]);
                    var definition = ResolveItemFromTags(tags);

                    if (definition != null)
                    {
                        info.ShortName = definition.shortname;
                        info.ItemName = DisplayNameOf(definition);
                    }
                    else if (_localSkins.TryGetValue(skinId, out var local))
                    {
                        // Steam knows the art, the game's own skin table knows the item.
                        info.ShortName = local.ShortName;
                        info.ItemName = local.ItemName;
                        info.Source = "workshop + " + local.Source;
                    }
                    else
                    {
                        info.Note = "Tags matched no item on this server";
                    }
                }
            }
            catch (Exception e)
            {
                info.Failed = true;
                info.Note = "Steam sent a response this plugin could not read";
                PrintWarning($"Bad GetPublishedFileDetails JSON for skin {skinId}: {e.Message}");
            }

            StoreSkin(skinId, info);

            // Only worth the bandwidth when there is no item to render the skin on - see
            // AddSkinIcon, where the client's own render always wins.
            if (!info.HasItem && !string.IsNullOrEmpty(info.PreviewUrl))
                DownloadSkinImage(skinId, info);
        }

        private void StoreSkin(ulong skinId, SkinInfo info)
        {
            _skinStore.Skins[skinId.ToString(CultureInfo.InvariantCulture)] = info;
            SaveSkinStore();
            QueueSkinRedraw();
        }

        // ItemDefinition lookup by English display name, which is what a Workshop tag carries.
        private Dictionary<string, ItemDefinition> _byDisplayName;

        private ItemDefinition ResolveItemFromTags(IEnumerable<string> tags)
        {
            if (tags == null)
                return null;

            if (_byDisplayName == null)
            {
                _byDisplayName = new Dictionary<string, ItemDefinition>(StringComparer.OrdinalIgnoreCase);
                foreach (var definition in _catalog)
                {
                    var name = DisplayNameOf(definition);
                    if (!string.IsNullOrEmpty(name) && !_byDisplayName.ContainsKey(name))
                        _byDisplayName[name] = definition;
                }
            }

            foreach (var tag in tags)
            {
                if (tag != null && _byDisplayName.TryGetValue(tag, out var hit))
                    return hit;
            }

            return null;
        }

        #endregion

        #region Skin preview images

        /// <summary>
        /// The FileStorage CRC for a skin's cached preview, publishing the file on first use.
        /// Null means there is no picture to draw yet.
        /// </summary>
        private string SkinPng(ulong skinId)
        {
            if (skinId == 0)
                return null;

            if (_skinPng.TryGetValue(skinId, out var crc))
                return crc;

            var path = SkinImagePath(skinId);
            if (!File.Exists(path))
                return null;

            try
            {
                var bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0 || CommunityEntity.ServerInstance == null)
                    return null;

                var stored = FileStorage.server
                    .StoreByCrc(CommunityEntity.ServerInstance.net.ID, FileStorage.Type.png, bytes)
                    .ToString(CultureInfo.InvariantCulture);

                _skinPng[skinId] = stored;
                return stored;
            }
            catch (Exception e)
            {
                PrintWarning($"Could not publish the cached preview for skin {skinId}: {e.Message}");
                return null;
            }
        }

        private void DownloadSkinImage(ulong skinId, SkinInfo info)
        {
            if (string.IsNullOrEmpty(info.PreviewUrl) || File.Exists(SkinImagePath(skinId)))
                return;

            if (!_skinPending.Add(skinId))
                return;

            ServerMgr.Instance.StartCoroutine(DownloadSkinImageRoutine(skinId, info));
        }

        /// <summary>
        /// Steam's preview images are full-size screenshots. Its image host resizes on request,
        /// so ask for something an icon-sized slot can actually use.
        /// </summary>
        private static string ThumbUrl(string url)
        {
            if (string.IsNullOrEmpty(url) || url.IndexOf('?') >= 0)
                return url;

            // Both hosts Steam hands out for preview art honour the same resize query. Verified
            // live: 384 KB of 512x512 JPEG becomes 24 KB at 128x128, and the slot it lands in is
            // 40 pixels wide.
            var resizable = url.IndexOf("steamusercontent", StringComparison.OrdinalIgnoreCase) >= 0
                || url.IndexOf("steamuserimages", StringComparison.OrdinalIgnoreCase) >= 0;

            return resizable
                ? url + "?imw=128&imh=128&ima=fit&impolicy=Letterbox&letterbox=false"
                : url;
        }

        private System.Collections.IEnumerator DownloadSkinImageRoutine(ulong skinId, SkinInfo info)
        {
            var request = UnityEngine.Networking.UnityWebRequest.Get(ThumbUrl(info.PreviewUrl).Replace("http://", "https://"));
            yield return request.SendWebRequest();

            var failure = request.result != UnityEngine.Networking.UnityWebRequest.Result.Success
                ? request.error
                : null;
            var data = failure == null ? request.downloadHandler?.data : null;
            request.Dispose();

            _skinPending.Remove(skinId);

            if (_unloaded)
                yield break;

            if (failure != null)
            {
                PrintWarning($"Preview download failed for skin {skinId}: {failure}");
                yield break;
            }

            if (data == null || data.Length == 0)
                yield break;

            byte[] png = null;
            var texture = new Texture2D(2, 2);
            try
            {
                if (texture.LoadImage(data))
                    png = texture.EncodeToPNG();
            }
            catch (Exception e)
            {
                PrintWarning($"Preview for skin {skinId} could not be decoded: {e.Message}");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }

            if (png == null || png.Length == 0 || png.Length > SkinMaxImageBytes)
                yield break;

            try
            {
                Directory.CreateDirectory(SkinImageDir);
                File.WriteAllBytes(SkinImagePath(skinId), png);
            }
            catch (Exception e)
            {
                PrintWarning($"Could not cache the preview for skin {skinId}: {e.Message}");
                yield break;
            }

            info.HasImage = true;
            SaveSkinStore();
            QueueSkinRedraw();
        }

        /// <summary>
        /// Lookups land one at a time and out of order. Coalesce them into a single redraw so a
        /// page of fresh skins does not rebuild the window once per answer.
        /// </summary>
        private void QueueSkinRedraw()
        {
            if (_skinRedrawQueued || _states.Count == 0)
                return;

            _skinRedrawQueued = true;
            timer.Once(0.4f, () =>
            {
                _skinRedrawQueued = false;

                foreach (var entry in _states.ToList())
                {
                    var player = BasePlayer.FindByID(entry.Key);
                    if (player == null || !player.IsConnected)
                        continue;

                    // Only the two places a skin is actually drawn.
                    if (entry.Value.Picker != null)
                        continue;
                    if (entry.Value.Edit == null && entry.Value.Tab != Tab.Overrides)
                        continue;

                    Draw(player, entry.Value);
                }
            });
        }

        #endregion

        #region Skin presentation

        /// <summary>The name a skin card leads with: the base item, falling back to the skin.</summary>
        private string SkinLabel(ulong skinId)
        {
            var info = GetSkin(skinId);

            if (info != null && !string.IsNullOrEmpty(info.ItemName))
                return info.ItemName;
            if (info != null && !string.IsNullOrEmpty(info.Title))
                return info.Title;

            return SkinPending(skinId) ? "resolving…" : "skin " + skinId;
        }

        /// <summary>
        /// The editor's header line, built to read like the item case:
        /// "Dragon AK  (Assault Rifle - rifle.ak, Skin ID: 1234567890)".
        /// </summary>
        private string SkinSubtitle(ulong skinId)
        {
            if (skinId == 0)
                return "no skin ID entered";

            var info = GetSkin(skinId);
            var tail = $"Skin ID: {skinId}";

            if (info != null && info.HasItem)
            {
                var lead = string.IsNullOrEmpty(info.Title) ? info.ItemName : info.Title;
                return $"{lead}  ({info.ItemName} · {info.ShortName} · {tail})";
            }

            if (info != null && !string.IsNullOrEmpty(info.Title))
                return $"{info.Title}  (base item unknown · {tail})";

            if (SkinPending(skinId))
                return $"{tail}  (looking the skin up on Steam…)";

            var note = info != null && !string.IsNullOrEmpty(info.Note) ? info.Note : "not resolved yet";
            return $"{tail}  ({note})";
        }

        /// <summary>
        /// A skin's icon: the base item rendered with the skin applied, otherwise the cached
        /// Workshop preview, otherwise a placeholder.
        /// </summary>
        private void AddSkinIcon(CuiElementContainer c, string parent, ulong skinId,
            float x, float y, float w, float h)
        {
            var info = GetSkin(skinId);
            var definition = info != null ? FindDefinition(info.ShortName) : null;

            // The client's own render, which is what the browser's tiles show. Using it here too
            // means a skin looks the same on a card, in the editor header and in the browser -
            // the Workshop preview is a different picture entirely (a posed screenshot).
            if (definition != null)
            {
                AddItemIcon(c, parent, definition, skinId, x, y, w, h);
                return;
            }

            // Nothing to render the skin on, so the Workshop's own art is all that is left.
            var png = SkinPng(skinId);
            if (png != null)
            {
                c.Add(new CuiElement
                {
                    Parent = parent,
                    Name = NextName(),
                    Components =
                    {
                        new CuiRawImageComponent { Png = png, Color = "1 1 1 1" },
                        Rect(x, y, w, h),
                    },
                });
                return;
            }

            var placeholder = AddPanel(c, parent, x, y, w, h, ColField);
            AddText(c, placeholder, SkinPending(skinId) ? "…" : "?", 0, 0, w, h,
                Mathf.RoundToInt(h * 0.5f), ColTextDim, TextAnchor.MiddleCenter);
        }

        #endregion

        #region Config file access

        private string TargetConfigPath => Path.Combine(Interface.Oxide.ConfigDirectory, TargetConfigName);

        private DateTime DiskStamp()
        {
            try
            {
                return File.Exists(TargetConfigPath)
                    ? File.GetLastWriteTimeUtc(TargetConfigPath)
                    : DateTime.MinValue;
            }
            catch (Exception)
            {
                return DateTime.MinValue;
            }
        }

        private JObject ReadTargetConfig(out string error)
        {
            error = null;

            try
            {
                if (!File.Exists(TargetConfigPath))
                {
                    error = $"{TargetConfigName} does not exist. Load Recycle Manager once so it writes its config.";
                    return null;
                }

                var text = File.ReadAllText(TargetConfigPath);
                var parsed = JObject.Parse(text);
                NormalizeConfig(parsed);
                return parsed;
            }
            catch (Exception e)
            {
                error = $"Could not read {TargetConfigName}: {e.Message}";
                return null;
            }
        }

        // Guarantees every section and map this UI writes to exists, so the rest of the
        // plugin never has to null-check its way down the tree.
        private static void NormalizeConfig(JObject config)
        {
            EnsureObject(config, SecEditUi);
            EnsureObject(config, SecSpeed);
            EnsureObject(config, SecEfficiency);
            EnsureObject(config, SecRestricted);
            EnsureObject(config, SecMaxItems);
            EnsureObject(config, SecOutputMult);
            EnsureObject(config, SecOverride);

            var speed = (JObject)config[SecSpeed];
            EnsureObject(speed, KeySpeedByShortName);
            EnsureArray(speed, KeySpeedByPermission);

            var restricted = (JObject)config[SecRestricted];
            EnsureArray(restricted, KeyRestrictShortName);
            EnsureArray(restricted, KeyRestrictSkinId);
            EnsureArray(restricted, KeyRestrictDisplayName);

            var maxItems = (JObject)config[SecMaxItems];
            EnsureObject(maxItems, KeyStackByShortName);

            var outputMult = (JObject)config[SecOutputMult];
            EnsureObject(outputMult, KeyOutMultByShortName);

            var overrides = (JObject)config[SecOverride];
            EnsureObject(overrides, KeyOverrideShortName);
            EnsureObject(overrides, KeyOverrideSkinId);
            EnsureObject(overrides, KeyOverrideDisplayName);

            // Grid stage table (Recycle Manager 2.3.0). Older versions ignore these sections.
            EnsureObject(config, SecStages);
            var stages = (JObject)config[SecStages];
            if (stages["Enabled"] == null || stages["Enabled"].Type != JTokenType.Boolean)
            {
                stages["Enabled"] = false;
            }

            foreach (var type in StageTypes)
            {
                EnsureStageArray(stages, type + " recycler");
            }

            EnsureObject(config, SecBanner);
            var banner = (JObject)config[SecBanner];
            if (banner["Enabled"] == null || banner["Enabled"].Type != JTokenType.Boolean)
            {
                banner["Enabled"] = true;
            }
        }

        private static void EnsureStageArray(JObject stages, string key)
        {
            var existing = stages[key] as JArray ?? new JArray();
            var byStage = new JObject[StageCount];
            foreach (var token in existing)
            {
                if (token is JObject entry && entry[KeyStageNumber] != null
                    && entry[KeyStageNumber].Type == JTokenType.Integer)
                {
                    var stage = entry.Value<int>(KeyStageNumber);
                    if (stage >= 0 && stage < StageCount && byStage[stage] == null)
                        byStage[stage] = entry;
                }
            }

            var array = new JArray();
            for (var i = 0; i < StageCount; i++)
            {
                var entry = byStage[i] ?? new JObject { [KeyStageNumber] = i };
                foreach (var field in new[] { KeyStageCanRun, KeyStageTime, KeyStageEfficiency })
                {
                    if (entry[field] == null)
                        entry[field] = JValue.CreateNull();
                }

                array.Add(entry);
            }

            stages[key] = array;
        }

        private static JObject StageEntry(JObject config, string type, int stage)
        {
            var array = Sec(config, SecStages)?[type + " recycler"] as JArray;
            if (array == null)
                return null;

            foreach (var token in array)
            {
                if (token is JObject entry && entry[KeyStageNumber] != null && entry.Value<int>(KeyStageNumber) == stage)
                    return entry;
            }

            return null;
        }

        private static float? StageFloat(JObject entry, string key)
        {
            var token = entry?[key];
            return token != null && (token.Type == JTokenType.Float || token.Type == JTokenType.Integer)
                ? token.Value<float>()
                : (float?)null;
        }

        private static bool? StageBool(JObject entry, string key)
        {
            var token = entry?[key];
            return token != null && token.Type == JTokenType.Boolean ? token.Value<bool>() : (bool?)null;
        }

        private static RecyclerConfig.RecyclerType StageRecyclerType(string type)
        {
            switch (type)
            {
                case "Yellow": return RecyclerConfig.RecyclerType.Yellow;
                case "Red": return RecyclerConfig.RecyclerType.Red;
                default: return RecyclerConfig.RecyclerType.Green;
            }
        }

        // Recycler.GetRecyclerStats / RequiresPowergrid for any type and stage (same rules as Recycle Manager).
        private static void VanillaStageStats(RecyclerConfig.RecyclerType type, int stage,
            out float efficiency, out float duration, out bool canRun)
        {
            efficiency = 0;
            duration = 0;
            canRun = true;

            var recyclerConfig = RecyclerConfig.instance;
            if (recyclerConfig == null || !recyclerConfig.TryGetConfigForType(type, out var zone))
                return;

            var enabled = Powergrid.enabled;
            var efficiencyBuff = type != RecyclerConfig.RecyclerType.Green || Powergrid.greenRecyclerFullEfficiencyStage < 0
                ? enabled && stage >= zone.efficiencyBuffPowergridStage && zone.efficiencyBuffPowergridStage > 0
                : stage >= Powergrid.greenRecyclerFullEfficiencyStage && zone.efficiencyBuffPowergridStage > 0;
            var durationBuff = enabled && stage >= zone.durationBuffPowergridStage && zone.durationBuffPowergridStage > 0;

            efficiency = efficiencyBuff ? zone.powergridEfficiency : zone.efficiency;
            duration = durationBuff ? zone.powergridDuration : zone.duration;
            canRun = !enabled || zone.requiredPowergridStageToUse <= 0 || stage >= zone.requiredPowergridStageToUse;
        }

        // What a blank time cell falls back to: the Speed tab when it is on, else vanilla.
        private static float StageDefaultTime(JObject config, string type, int stage, out string source)
        {
            var recyclerType = StageRecyclerType(type);
            VanillaStageStats(recyclerType, stage, out _, out var vanillaDuration, out _);

            if (!GetBool(config, SecSpeed, "Enabled") || GetBool(config, SecStages, "Enabled"))
            {
                source = "vanilla";
                return vanillaDuration;
            }

            source = "old tab";
            switch (recyclerType)
            {
                case RecyclerConfig.RecyclerType.Yellow:
                    return GetFloat(config, SecSpeed, "Yellow recycler time (seconds)", vanillaDuration);
                case RecyclerConfig.RecyclerType.Red:
                    return GetFloat(config, SecSpeed, "Red recycler time (seconds)", vanillaDuration);
            }

            var gridPower = RecyclerConfig.instance != null
                && RecyclerConfig.instance.TryGetConfigForType(recyclerType, out var zone)
                && Powergrid.enabled && stage >= zone.durationBuffPowergridStage && zone.durationBuffPowergridStage > 0;

            return gridPower
                ? GetFloat(config, SecSpeed, "Green recycler time with grid power (seconds)", vanillaDuration)
                : GetFloat(config, SecSpeed, "Green recycler time without grid power (seconds)", vanillaDuration);
        }

        // Old per-type values (Speed / Efficiency tabs) only count while the stage table is off.
        private static bool LegacyRatesActive(JObject config)
        {
            if (GetBool(config, SecStages, "Enabled"))
                return false;

            for (var i = 0; i < StageTypes.Length; i++)
            {
                for (var stage = 0; stage < StageCount; stage++)
                {
                    VanillaStageStats(StageRecyclerType(StageTypes[i]), stage, out var vanillaEfficiency, out var vanillaDuration, out _);
                    if (Mathf.Abs(StageDefaultTime(config, StageTypes[i], stage, out _) - vanillaDuration) > 0.001f
                        || Mathf.Abs(StageDefaultEfficiency(config, StageTypes[i], stage, out _) - vanillaEfficiency) > 0.0001f)
                        return true;
                }
            }

            return false;
        }

        // Copies whatever the old tabs give each type and stage into blank cells, then switches the table on.
        private static void MigrateLegacyRates(JObject config)
        {
            foreach (var type in StageTypes)
            {
                for (var stage = 0; stage < StageCount; stage++)
                {
                    var entry = StageEntry(config, type, stage);
                    if (entry == null)
                        continue;

                    VanillaStageStats(StageRecyclerType(type), stage, out var vanillaEfficiency, out var vanillaDuration, out _);
                    var time = StageDefaultTime(config, type, stage, out _);
                    var efficiency = StageDefaultEfficiency(config, type, stage, out _);

                    if (StageFloat(entry, KeyStageTime) == null && Mathf.Abs(time - vanillaDuration) > 0.001f)
                        entry[KeyStageTime] = time;

                    if (StageFloat(entry, KeyStageEfficiency) == null && Mathf.Abs(efficiency - vanillaEfficiency) > 0.0001f)
                        entry[KeyStageEfficiency] = efficiency;
                }
            }

            Sec(config, SecStages)["Enabled"] = true;
            Sec(config, SecEfficiency)["Enabled"] = false;
        }

        // What a blank efficiency cell falls back to: the Efficiency tab when it is on, else vanilla.
        private static float StageDefaultEfficiency(JObject config, string type, int stage, out string source)
        {
            var recyclerType = StageRecyclerType(type);
            VanillaStageStats(recyclerType, stage, out var vanillaEfficiency, out _, out _);

            if (!GetBool(config, SecEfficiency, "Enabled") || GetBool(config, SecStages, "Enabled"))
            {
                source = "vanilla";
                return vanillaEfficiency;
            }

            source = "old tab";
            switch (recyclerType)
            {
                case RecyclerConfig.RecyclerType.Yellow:
                    return GetFloat(config, SecEfficiency, "Yellow recycler efficiency", vanillaEfficiency);
                case RecyclerConfig.RecyclerType.Red:
                    return GetFloat(config, SecEfficiency, "Red recycler efficiency", vanillaEfficiency);
            }

            var gridPower = false;
            if (RecyclerConfig.instance != null && RecyclerConfig.instance.TryGetConfigForType(recyclerType, out var zone))
            {
                gridPower = Powergrid.greenRecyclerFullEfficiencyStage < 0
                    ? Powergrid.enabled && stage >= zone.efficiencyBuffPowergridStage && zone.efficiencyBuffPowergridStage > 0
                    : stage >= Powergrid.greenRecyclerFullEfficiencyStage && zone.efficiencyBuffPowergridStage > 0;
            }

            return gridPower
                ? GetFloat(config, SecEfficiency, "Green recycler efficiency with grid power", vanillaEfficiency)
                : GetFloat(config, SecEfficiency, "Green recycler efficiency without grid power", vanillaEfficiency);
        }

        private static void EnsureObject(JObject parent, string key)
        {
            if (!(parent[key] is JObject))
            {
                parent[key] = new JObject();
            }
        }

        private static void EnsureArray(JObject parent, string key)
        {
            if (!(parent[key] is JArray))
            {
                parent[key] = new JArray();
            }
        }

        private bool WriteTargetConfig(JObject config, out string error)
        {
            error = null;

            try
            {
                var text = JsonConvert.SerializeObject(config, Formatting.Indented);
                File.WriteAllText(TargetConfigPath, text);
                return true;
            }
            catch (Exception e)
            {
                error = $"Could not write {TargetConfigName}: {e.Message}";
                return false;
            }
        }

        // "oxide/config/RecycleManager.json" on Oxide, "carbon/configs/RecycleManager.json" on Carbon.
        private string ConfigPathForDisplay()
        {
            var dir = Interface.Oxide.ConfigDirectory.TrimEnd('/', '\\');
            var parent = Path.GetFileName(Path.GetDirectoryName(dir) ?? "");
            return $"{parent}/{Path.GetFileName(dir)}/{TargetConfigName}".TrimStart('/');
        }

        private void ReloadTargetPlugin()
        {
            rust.RunServerCommand("oxide.reload", TargetPluginName);
        }

        #endregion

        #region Model - overrides

        private static string FmtNum(float value)
        {
            return value.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static bool TryNum(string text, out float value)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static JObject Sec(JObject config, string section)
        {
            return (JObject)config[section];
        }

        private static JObject OverrideMap(JObject config, KeyType keyType)
        {
            var overrides = Sec(config, SecOverride);
            switch (keyType)
            {
                case KeyType.Skin: return (JObject)overrides[KeyOverrideSkinId];
                case KeyType.DisplayName: return (JObject)overrides[KeyOverrideDisplayName];
                default: return (JObject)overrides[KeyOverrideShortName];
            }
        }

        private static JArray RestrictList(JObject config, KeyType keyType)
        {
            var restricted = Sec(config, SecRestricted);
            switch (keyType)
            {
                case KeyType.Skin: return (JArray)restricted[KeyRestrictSkinId];
                case KeyType.DisplayName: return (JArray)restricted[KeyRestrictDisplayName];
                default: return (JArray)restricted[KeyRestrictShortName];
            }
        }

        private static bool RestrictContains(JObject config, KeyType keyType, string key)
        {
            var list = RestrictList(config, keyType);
            var caseSensitive = keyType == KeyType.Skin;

            foreach (var token in list)
            {
                var text = token.ToString();
                if (caseSensitive
                    ? string.Equals(text, key, StringComparison.Ordinal)
                    : string.Equals(text, key, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static void RestrictRemove(JObject config, KeyType keyType, string key)
        {
            var list = RestrictList(config, keyType);
            var caseSensitive = keyType == KeyType.Skin;

            for (var i = list.Count - 1; i >= 0; i--)
            {
                var text = list[i].ToString();
                if (caseSensitive
                    ? string.Equals(text, key, StringComparison.Ordinal)
                    : string.Equals(text, key, StringComparison.OrdinalIgnoreCase))
                {
                    list.RemoveAt(i);
                }
            }
        }

        private static void RestrictAdd(JObject config, KeyType keyType, string key)
        {
            if (RestrictContains(config, keyType, key))
                return;

            var list = RestrictList(config, keyType);
            if (keyType == KeyType.Skin && ulong.TryParse(key, out var skinId))
            {
                list.Add(new JValue(skinId));
            }
            else
            {
                list.Add(new JValue(key));
            }
        }

        private static JToken OverrideGet(JObject config, KeyType keyType, string key)
        {
            var map = OverrideMap(config, keyType);
            foreach (var property in map.Properties())
            {
                var match = keyType == KeyType.Skin
                    ? string.Equals(property.Name, key, StringComparison.Ordinal)
                    : string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase);

                if (match)
                    return property.Value;
            }

            return null;
        }

        private static void OverrideRemove(JObject config, KeyType keyType, string key)
        {
            var map = OverrideMap(config, keyType);
            var names = map.Properties()
                .Where(p => keyType == KeyType.Skin
                    ? string.Equals(p.Name, key, StringComparison.Ordinal)
                    : string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Name)
                .ToList();

            foreach (var name in names)
            {
                map.Remove(name);
            }
        }

        private List<OverrideRow> BuildRows(JObject config)
        {
            var rows = new Dictionary<string, OverrideRow>();

            foreach (KeyType keyType in Enum.GetValues(typeof(KeyType)))
            {
                foreach (var token in RestrictList(config, keyType))
                {
                    var key = token.ToString();
                    if (string.IsNullOrWhiteSpace(key))
                        continue;

                    var row = MakeRow(keyType, key);
                    row.Mode = OutputMode.NotRecyclable;
                    rows[$"{(int)keyType}|{key.ToLowerInvariant()}"] = row;
                }

                foreach (var property in OverrideMap(config, keyType).Properties())
                {
                    var key = property.Name;
                    if (string.IsNullOrWhiteSpace(key))
                        continue;

                    var id = $"{(int)keyType}|{key.ToLowerInvariant()}";
                    var products = property.Value as JArray;

                    if (rows.TryGetValue(id, out var existing))
                    {
                        // Restricted wins at runtime: RecycleManager rejects the input before
                        // it ever consults the override table.
                        existing.ProductCount = products?.Count ?? 0;
                        continue;
                    }

                    var row = MakeRow(keyType, key);
                    row.Mode = OutputMode.CustomOutput;
                    row.ProductCount = products?.Count ?? 0;
                    rows[id] = row;
                }
            }

            return rows.Values
                .OrderBy(r => r.KeyType)
                .ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private OverrideRow MakeRow(KeyType keyType, string key)
        {
            var row = new OverrideRow { KeyType = keyType, Key = key };

            if (keyType == KeyType.Item)
            {
                row.Definition = FindDefinition(key);
                row.Label = row.Definition != null ? DisplayNameOf(row.Definition) : key;
            }
            else if (keyType == KeyType.Skin && ulong.TryParse(key, out var skinId))
            {
                var info = GetSkin(skinId);
                row.SkinId = skinId;
                row.Definition = info != null ? FindDefinition(info.ShortName) : null;
                row.Label = SkinLabel(skinId);
                row.SkinTitle = info?.Title ?? "";
            }
            else
            {
                row.Label = key;
            }

            return row;
        }

        private EntryEdit LoadEntry(JObject config, KeyType keyType, string key)
        {
            var edit = new EntryEdit
            {
                IsNew = false,
                OriginalKeyType = keyType,
                OriginalKey = key,
                KeyType = keyType,
            };

            switch (keyType)
            {
                case KeyType.Item:
                    edit.ShortName = key;
                    break;
                case KeyType.Skin:
                    edit.SkinId = ulong.TryParse(key, out var skinId) ? skinId : 0UL;
                    break;
                case KeyType.DisplayName:
                    edit.DisplayName = key;
                    break;
            }

            var products = OverrideGet(config, keyType, key) as JArray;
            if (products != null)
            {
                foreach (var token in products)
                {
                    var entry = token as JObject;
                    if (entry == null)
                        continue;

                    edit.Products.Add(new OutProduct
                    {
                        ShortName = entry.Value<string>(KeyIngShortName) ?? "",
                        SkinId = entry[KeyIngSkinId] != null ? entry.Value<ulong>(KeyIngSkinId) : 0UL,
                        DisplayName = entry.Value<string>(KeyIngDisplayName) ?? "",
                        Amount = entry[KeyIngAmount] != null ? entry.Value<float>(KeyIngAmount) : 0f,
                    });
                }
            }

            if (RestrictContains(config, keyType, key))
            {
                edit.Mode = OutputMode.NotRecyclable;
            }
            else if (products != null)
            {
                edit.Mode = OutputMode.CustomOutput;
            }
            else
            {
                edit.Mode = OutputMode.DefaultOutput;
            }

            return edit;
        }

        private string EntryKey(EntryEdit edit)
        {
            switch (edit.KeyType)
            {
                case KeyType.Skin: return edit.SkinId.ToString(CultureInfo.InvariantCulture);
                case KeyType.DisplayName: return edit.DisplayName ?? "";
                default: return edit.ShortName ?? "";
            }
        }

        private string ValidateEntry(EntryEdit edit)
        {
            switch (edit.KeyType)
            {
                case KeyType.Item:
                    if (string.IsNullOrWhiteSpace(edit.ShortName))
                        return "Pick an item first.";
                    if (FindDefinition(edit.ShortName) == null)
                        return $"Unknown item short name '{edit.ShortName}'.";
                    break;

                case KeyType.Skin:
                    if (edit.SkinId == 0)
                        return "Enter a non-zero skin ID.";
                    break;

                case KeyType.DisplayName:
                    if (string.IsNullOrWhiteSpace(edit.DisplayName))
                        return "Enter the custom item's display name.";
                    break;
            }

            if (edit.Mode != OutputMode.CustomOutput)
                return null;

            if (edit.Products.Count == 0)
                return "A custom output needs at least one product, or switch to Default output.";

            foreach (var product in edit.Products)
            {
                if (string.IsNullOrWhiteSpace(product.ShortName) || FindDefinition(product.ShortName) == null)
                    return $"Output product '{product.ShortName}' is not a valid item.";

                if (product.Amount < 0)
                    return "Output amounts cannot be negative.";
            }

            return null;
        }

        private void ApplyEntry(JObject config, EntryEdit edit)
        {
            // Drop the previous location first so a key-type or key change moves cleanly
            // instead of leaving an orphan behind.
            if (!edit.IsNew)
            {
                RestrictRemove(config, edit.OriginalKeyType, edit.OriginalKey);
                OverrideRemove(config, edit.OriginalKeyType, edit.OriginalKey);
            }

            var key = EntryKey(edit);
            RestrictRemove(config, edit.KeyType, key);
            OverrideRemove(config, edit.KeyType, key);

            switch (edit.Mode)
            {
                case OutputMode.NotRecyclable:
                    RestrictAdd(config, edit.KeyType, key);
                    break;

                case OutputMode.DefaultOutput:
                    // Vanilla behaviour is the absence of both records. Nothing to write.
                    break;

                case OutputMode.CustomOutput:
                    var products = new JArray();
                    foreach (var product in edit.Products)
                    {
                        var entry = new JObject
                        {
                            [KeyIngShortName] = product.ShortName,
                        };

                        if (product.SkinId != 0)
                        {
                            entry[KeyIngSkinId] = product.SkinId;
                        }

                        if (!string.IsNullOrWhiteSpace(product.DisplayName))
                        {
                            entry[KeyIngDisplayName] = product.DisplayName;
                        }

                        entry[KeyIngAmount] = product.Amount;
                        products.Add(entry);
                    }

                    OverrideMap(config, edit.KeyType)[key] = products;
                    break;
            }
        }

        private void DeleteEntry(JObject config, KeyType keyType, string key)
        {
            RestrictRemove(config, keyType, key);
            OverrideRemove(config, keyType, key);
        }

        // Mirrors RecycleManager.GetVanillaOutput so "reset to vanilla" produces exactly the
        // numbers the game would have produced.
        private List<OutProduct> VanillaOutput(ItemDefinition definition)
        {
            var result = new List<OutProduct>();
            var blueprint = definition?.Blueprint;
            if (blueprint?.ingredients == null)
                return result;

            if (blueprint.scrapFromRecycle > 0)
            {
                result.Add(new OutProduct { ShortName = "scrap", Amount = blueprint.scrapFromRecycle });
            }

            foreach (var ingredient in blueprint.ingredients)
            {
                if (ingredient.itemid == ScrapItemId)
                    continue;

                var amount = ingredient.amount / blueprint.amountToCreate * ClassicRecycleEfficiency;
                if (amount > 1)
                {
                    amount = Mathf.CeilToInt(amount);
                }

                result.Add(new OutProduct
                {
                    ShortName = ingredient.itemDef.shortname,
                    Amount = amount,
                });
            }

            return result;
        }

        private List<ItemDefinition> SearchCatalog(string query, bool recyclableOnly, bool skinnableOnly = false)
        {
            IEnumerable<ItemDefinition> source = _catalog;

            if (recyclableOnly)
            {
                source = source.Where(d => d.Blueprint != null);
            }

            if (skinnableOnly)
            {
                source = source.Where(ItemHasSkins);
            }

            if (!string.IsNullOrWhiteSpace(query))
            {
                var q = query.Trim();
                source = source.Where(d =>
                    d.shortname.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || DisplayNameOf(d).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            return source.ToList();
        }

        #endregion

        #region Scalar setting table

        private class Setting
        {
            public string Section;
            public string Key;
            public bool IsBool;
            public float Min;
            public float Max;
            public string Label;
            public string Hint;
        }

        private static readonly Dictionary<string, Setting> Settings = new Dictionary<string, Setting>
        {
            ["editui"] = new Setting { Section = SecEditUi, Key = "Enabled", IsBool = true, Label = "In-recycler edit UI", Hint = "Shows the Admin button on the recycler loot panel" },
            ["speed.on"] = new Setting { Section = SecSpeed, Key = "Enabled", IsBool = true, Label = "Speed permissions and item multipliers", Hint = "Switches on both lists below. Seconds per recycler type and stage are on the Grid stages tab." },
            ["speed.yellow"] = new Setting { Section = SecSpeed, Key = "Yellow recycler time (seconds)", Min = 0f, Max = 600f, Label = "Yellow recycler", Hint = "Seconds per cycle in safe zones" },
            ["speed.greenoff"] = new Setting { Section = SecSpeed, Key = "Green recycler time without grid power (seconds)", Min = 0f, Max = 600f, Label = "Green, no grid power", Hint = "Seconds per cycle" },
            ["speed.greenon"] = new Setting { Section = SecSpeed, Key = "Green recycler time with grid power (seconds)", Min = 0f, Max = 600f, Label = "Green, grid power", Hint = "Seconds per cycle" },
            ["speed.red"] = new Setting { Section = SecSpeed, Key = "Red recycler time (seconds)", Min = 0f, Max = 600f, Label = "Red recycler", Hint = "Seconds per cycle" },
            ["eff.on"] = new Setting { Section = SecEfficiency, Key = "Enabled", IsBool = true, Label = "Custom recycle efficiency", Hint = "Master switch for every value on this tab" },
            ["eff.yellow"] = new Setting { Section = SecEfficiency, Key = "Yellow recycler efficiency", Min = 0f, Max = 10f, Label = "Yellow recycler", Hint = "Fraction of ingredients returned" },
            ["eff.greenoff"] = new Setting { Section = SecEfficiency, Key = "Green recycler efficiency without grid power", Min = 0f, Max = 10f, Label = "Green, no grid power", Hint = "Fraction of ingredients returned" },
            ["eff.greenon"] = new Setting { Section = SecEfficiency, Key = "Green recycler efficiency with grid power", Min = 0f, Max = 10f, Label = "Green, grid power", Hint = "Fraction of ingredients returned" },
            ["eff.red"] = new Setting { Section = SecEfficiency, Key = "Red recycler efficiency", Min = 0f, Max = 10f, Label = "Red recycler", Hint = "Fraction of ingredients returned" },
            ["stages.on"] = new Setting { Section = SecStages, Key = "Enabled", IsBool = true, Label = "Settings by grid stage", Hint = "Master switch for this tab (needs Recycle Manager 2.3.0+)" },
            ["banner.on"] = new Setting { Section = SecBanner, Key = "Enabled", IsBool = true, Label = "Rates banner", Hint = "One line on the recycler screen: type, grid stage, % returned, seconds" },
            ["stack.default"] = new Setting { Section = SecMaxItems, Key = "Default percent", Min = 0f, Max = 100f, Label = "Default stack percent", Hint = "Percent of a full stack consumed per cycle" },
            ["out.default"] = new Setting { Section = SecOutputMult, Key = "Default multiplier", Min = 0f, Max = 1000f, Label = "Default output multiplier", Hint = "Applied to every recycler output" },
        };

        private class MapDef
        {
            public string Section;
            public string Key;
            public string Title;
            public string ValueLabel;
            public float Default;
            public float Min;
            public float Max;
        }

        private static readonly Dictionary<string, MapDef> Maps = new Dictionary<string, MapDef>
        {
            ["speedmult"] = new MapDef { Section = SecSpeed, Key = KeySpeedByShortName, Title = "Recycle time multiplier by input item", ValueLabel = "x", Default = 1f, Min = 0f, Max = 100f },
            ["stackpct"] = new MapDef { Section = SecMaxItems, Key = KeyStackByShortName, Title = "Stack percent by input item", ValueLabel = "%", Default = 10f, Min = 0f, Max = 100f },
            ["outmult"] = new MapDef { Section = SecOutputMult, Key = KeyOutMultByShortName, Title = "Output multiplier by output item", ValueLabel = "x", Default = 1f, Min = 0f, Max = 1000f },
        };

        #endregion

        #region Commands

        private bool HasAccess(BasePlayer player)
        {
            return player != null && permission.UserHasPermission(player.UserIDString, PermissionAdmin);
        }

        private static string[] GetArgs(ConsoleSystem.Arg arg)
        {
            var count = arg.Args != null ? arg.Args.Length : 0;
            var result = new string[count];
            for (var i = 0; i < count; i++)
            {
                result[i] = arg.GetString(i);
            }

            return result;
        }

        private static string ArgAt(string[] args, int index)
        {
            return args != null && index >= 0 && index < args.Length ? args[index] : null;
        }

        private static string JoinFrom(string[] args, int index)
        {
            if (args == null || index >= args.Length)
                return "";

            return string.Join(" ", args.Skip(index)).Trim();
        }

        [ChatCommand("recyclemanagerui")]
        private void ChatUi(BasePlayer player, string command, string[] args)
        {
            if (!HasAccess(player))
            {
                SendReply(player, "You need the <color=#e0a020>recyclemanager.admin</color> permission.");
                return;
            }

            OpenUi(player);
        }

        [ConsoleCommand("recyclemanagerui")]
        private void ConsoleUi(ConsoleSystem.Arg arg)
        {
            var player = arg?.Player();
            if (player == null)
                return;

            if (!HasAccess(player))
                return;

            var args = GetArgs(arg);
            var sub = (ArgAt(args, 0) ?? "open").ToLowerInvariant();

            if (sub == "open")
            {
                OpenUi(player);
                return;
            }

            if (sub == "close")
            {
                CloseUi(player);
                return;
            }

            var state = GetState(player);
            if (state == null)
                return;

            HandleCommand(player, state, sub, args);
        }

        private UiState GetState(BasePlayer player)
        {
            return _states.TryGetValue(player.userID, out var state) ? state : null;
        }

        private void OpenUi(BasePlayer player)
        {
            var config = ReadTargetConfig(out var error);
            if (config == null)
            {
                SendReply(player, $"<color=#d04030>{error}</color>");
                return;
            }

            var state = new UiState
            {
                Config = config,
                DiskStamp = DiskStamp(),
            };

            if (plugins.Find(TargetPluginName) == null)
            {
                state.Status = "Recycle Manager is not loaded. Edits will apply when it loads.";
                state.StatusColor = ColAmber;
            }

            _states[player.userID] = state;

            CuiHelper.AddUi(player, new CuiElementContainer
            {
                new CuiElement
                {
                    Parent = "Overlay",
                    Name = UiCursor,
                    DestroyUi = UiCursor,
                    Components =
                    {
                        new CuiImageComponent { Color = ColClear },
                        new CuiNeedsCursorComponent(),
                        new CuiRectTransformComponent { AnchorMin = "0 0", AnchorMax = "0 0", OffsetMin = "0 0", OffsetMax = "1 1" },
                    },
                },
            });

            Draw(player, state);
        }

        private void CloseUi(BasePlayer player)
        {
            CuiHelper.DestroyUi(player, UiRoot);
            CuiHelper.DestroyUi(player, UiCursor);
            _states.Remove(player.userID);
        }

        private void HandleCommand(BasePlayer player, UiState state, string sub, string[] args)
        {
            switch (sub)
            {
                case "tab":
                {
                    if (Enum.TryParse(ArgAt(args, 1) ?? "", true, out Tab tab))
                    {
                        state.Tab = tab;
                        state.Edit = null;
                        state.Picker = null;
                    }

                    break;
                }

                case "set":
                {
                    ApplySetting(state, ArgAt(args, 1), JoinFrom(args, 2));
                    break;
                }

                case "toggle":
                {
                    ToggleSetting(state, ArgAt(args, 1));
                    break;
                }

                case "stagerun":
                {
                    // vanilla -> yes -> no -> vanilla
                    var entry = StageEntry(state.Config, ArgAt(args, 1) ?? "", int.TryParse(ArgAt(args, 2), out var stage) ? stage : -1);
                    if (entry == null)
                        break;

                    var current = StageBool(entry, KeyStageCanRun);
                    entry[KeyStageCanRun] = current == null ? new JValue(true) : current.Value ? new JValue(false) : JValue.CreateNull();
                    state.Dirty = true;
                    break;
                }

                case "stageset":
                {
                    var entry = StageEntry(state.Config, ArgAt(args, 1) ?? "", int.TryParse(ArgAt(args, 2), out var stage) ? stage : -1);
                    var field = ArgAt(args, 3);
                    if (entry == null || (field != "time" && field != "eff"))
                        break;

                    var key = field == "time" ? KeyStageTime : KeyStageEfficiency;
                    var text = JoinFrom(args, 4);
                    if (text.Length == 0)
                    {
                        entry[key] = JValue.CreateNull();
                    }
                    else if (TryNum(text.TrimEnd('%', 's', ' '), out var value))
                    {
                        // Accept "60%" as 0.6 in the efficiency column.
                        if (field == "eff" && text.TrimEnd().EndsWith("%"))
                            value /= 100f;

                        entry[key] = field == "time" ? Mathf.Clamp(value, 0f, 600f) : Mathf.Clamp(value, 0f, 10f);
                    }
                    else
                    {
                        break;
                    }

                    state.Dirty = true;
                    break;
                }

                case "stagemigrate":
                {
                    MigrateLegacyRates(state.Config);
                    state.Dirty = true;
                    state.Status = "Old per-recycler values copied into the stage table. Save and apply to use them.";
                    state.StatusColor = ColAmber;
                    break;
                }

                case "stagereset":
                {
                    var entry = StageEntry(state.Config, ArgAt(args, 1) ?? "", int.TryParse(ArgAt(args, 2), out var stage) ? stage : -1);
                    if (entry == null)
                        break;

                    entry[KeyStageCanRun] = JValue.CreateNull();
                    entry[KeyStageTime] = JValue.CreateNull();
                    entry[KeyStageEfficiency] = JValue.CreateNull();
                    state.Dirty = true;
                    break;
                }

                case "ovfilter":
                {
                    if (Enum.TryParse(ArgAt(args, 1) ?? "", true, out OverrideFilter filter))
                    {
                        state.Filter = filter;
                        state.Page = 0;
                    }

                    break;
                }

                case "ovsearch":
                {
                    state.Search = JoinFrom(args, 1);
                    state.Page = 0;
                    break;
                }

                case "ovpage":
                {
                    if (int.TryParse(ArgAt(args, 1), out var page))
                    {
                        state.Page = Mathf.Max(0, page);
                    }

                    break;
                }

                case "ovopen":
                {
                    if (Enum.TryParse(ArgAt(args, 1) ?? "", true, out KeyType keyType))
                    {
                        var key = JoinFrom(args, 2);
                        state.Edit = LoadEntry(state.Config, keyType, key);
                    }

                    break;
                }

                case "ovnew":
                {
                    state.Tab = Tab.Overrides;
                    state.Picker = new PickerState
                    {
                        Target = PickTarget.NewEntryItem,
                        RecyclableOnly = false,
                    };

                    break;
                }

                case "ovnewkey":
                {
                    // Create a skin-ID or display-name entry without going through the item picker.
                    if (Enum.TryParse(ArgAt(args, 1) ?? "", true, out KeyType keyType))
                    {
                        state.Tab = Tab.Overrides;
                        state.Edit = new EntryEdit
                        {
                            IsNew = true,
                            KeyType = keyType,
                            Mode = OutputMode.CustomOutput,
                        };
                    }

                    break;
                }

                case "edkeytype":
                {
                    if (state.Edit != null && Enum.TryParse(ArgAt(args, 1) ?? "", true, out KeyType keyType))
                    {
                        state.Edit.KeyType = keyType;
                        state.Edit.Error = "";
                    }

                    break;
                }

                case "edmode":
                {
                    if (state.Edit != null && Enum.TryParse(ArgAt(args, 1) ?? "", true, out OutputMode mode))
                    {
                        state.Edit.Mode = mode;
                        state.Edit.Error = "";

                        if (mode == OutputMode.CustomOutput && state.Edit.Products.Count == 0)
                        {
                            state.Edit.Products = VanillaOutput(FindDefinition(state.Edit.ShortName));
                        }
                    }

                    break;
                }

                case "eddisplay":
                {
                    if (state.Edit != null)
                    {
                        state.Edit.DisplayName = JoinFrom(args, 1);
                    }

                    break;
                }

                case "edskin":
                {
                    if (state.Edit != null)
                    {
                        state.Edit.SkinId = ulong.TryParse(JoinFrom(args, 1), out var skinId) ? skinId : 0UL;

                        // Start resolving straight away so the header fills in while the admin is
                        // still filling in the output products.
                        GetSkin(state.Edit.SkinId);
                    }

                    break;
                }

                case "edskinlookup":
                {
                    if (state.Edit != null && state.Edit.SkinId != 0)
                    {
                        RefreshSkin(state.Edit.SkinId);
                    }

                    break;
                }

                case "edskinbrowse":
                {
                    if (state.Edit != null)
                    {
                        state.Picker = new PickerState { Target = PickTarget.EntrySkin };
                    }

                    break;
                }

                case "edpick":
                {
                    if (state.Edit != null)
                    {
                        state.Picker = new PickerState { Target = PickTarget.EntryItem };
                    }

                    break;
                }

                case "edaddout":
                {
                    if (state.Edit != null)
                    {
                        if (state.Edit.Products.Count >= MaxOutputProducts)
                        {
                            state.Edit.Error = $"A recycler has only {MaxOutputProducts} output slots.";
                        }
                        else
                        {
                            state.Picker = new PickerState { Target = PickTarget.AddProduct };
                        }
                    }

                    break;
                }

                case "edrepout":
                {
                    if (state.Edit != null && int.TryParse(ArgAt(args, 1), out var index))
                    {
                        state.Picker = new PickerState { Target = PickTarget.ReplaceProduct, ProductIndex = index };
                    }

                    break;
                }

                case "edamount":
                {
                    if (state.Edit != null && int.TryParse(ArgAt(args, 1), out var index)
                        && index >= 0 && index < state.Edit.Products.Count)
                    {
                        if (TryNum(JoinFrom(args, 2), out var amount))
                        {
                            state.Edit.Products[index].Amount = Mathf.Max(0f, amount);
                        }
                    }

                    break;
                }

                case "edoutname":
                {
                    if (state.Edit != null && int.TryParse(ArgAt(args, 1), out var index)
                        && index >= 0 && index < state.Edit.Products.Count)
                    {
                        state.Edit.Products[index].DisplayName = JoinFrom(args, 2);
                    }

                    break;
                }

                case "edoutskinbrowse":
                {
                    if (state.Edit != null && int.TryParse(ArgAt(args, 1), out var browseIndex)
                        && browseIndex >= 0 && browseIndex < state.Edit.Products.Count)
                    {
                        state.Picker = new PickerState
                        {
                            Target = PickTarget.ProductSkin,
                            ProductIndex = browseIndex,
                            // A product's skin almost always belongs to the product itself, so
                            // open straight on that item's skins rather than the whole catalog.
                            SkinItem = ItemHasSkins(FindDefinition(state.Edit.Products[browseIndex].ShortName))
                                ? state.Edit.Products[browseIndex].ShortName
                                : null,
                        };
                    }

                    break;
                }

                case "edoutskin":
                {
                    if (state.Edit != null && int.TryParse(ArgAt(args, 1), out var index)
                        && index >= 0 && index < state.Edit.Products.Count)
                    {
                        state.Edit.Products[index].SkinId =
                            ulong.TryParse(JoinFrom(args, 2), out var skinId) ? skinId : 0UL;
                    }

                    break;
                }

                case "edrmout":
                {
                    if (state.Edit != null && int.TryParse(ArgAt(args, 1), out var index)
                        && index >= 0 && index < state.Edit.Products.Count)
                    {
                        state.Edit.Products.RemoveAt(index);
                    }

                    break;
                }

                case "edvanilla":
                {
                    if (state.Edit != null)
                    {
                        var definition = FindDefinition(state.Edit.ShortName);
                        if (definition == null)
                        {
                            state.Edit.Error = "Vanilla amounts need a real item. Pick one first.";
                        }
                        else
                        {
                            state.Edit.Products = VanillaOutput(definition);
                            state.Edit.Error = state.Edit.Products.Count == 0
                                ? "That item has no blueprint, so vanilla recycles it into nothing."
                                : "";
                        }
                    }

                    break;
                }

                case "edsave":
                {
                    if (state.Edit != null)
                    {
                        var error = ValidateEntry(state.Edit);
                        if (error != null)
                        {
                            state.Edit.Error = error;
                        }
                        else
                        {
                            ApplyEntry(state.Config, state.Edit);
                            state.Dirty = true;
                            state.Status = state.Edit.Mode == OutputMode.DefaultOutput
                                ? "Entry set to default output, which removes it from the list."
                                : "Entry staged. Press Save and apply to write it.";
                            state.StatusColor = ColTextDim;
                            state.Edit = null;
                        }
                    }

                    break;
                }

                case "eddelete":
                {
                    if (state.Edit != null && !state.Edit.IsNew)
                    {
                        DeleteEntry(state.Config, state.Edit.OriginalKeyType, state.Edit.OriginalKey);
                        state.Dirty = true;
                        state.Status = "Entry removed. Press Save and apply to write it.";
                        state.StatusColor = ColTextDim;
                    }

                    state.Edit = null;
                    break;
                }

                case "edcancel":
                {
                    state.Edit = null;
                    break;
                }

                case "pksearch":
                {
                    if (state.Picker != null)
                    {
                        state.Picker.Search = JoinFrom(args, 1);
                        state.Picker.Page = 0;
                    }

                    break;
                }

                case "pkpage":
                {
                    if (state.Picker != null && int.TryParse(ArgAt(args, 1), out var page))
                    {
                        state.Picker.Page = Mathf.Max(0, page);
                    }

                    break;
                }

                case "pkonlyrec":
                {
                    if (state.Picker != null)
                    {
                        state.Picker.RecyclableOnly = !state.Picker.RecyclableOnly;
                        state.Picker.Page = 0;
                    }

                    break;
                }

                case "pkpick":
                {
                    HandlePick(state, ArgAt(args, 1));
                    break;
                }

                case "pkonlyskin":
                {
                    if (state.Picker != null)
                    {
                        state.Picker.SkinnableOnly = !state.Picker.SkinnableOnly;
                        state.Picker.Page = 0;
                    }

                    break;
                }

                case "pkskin":
                {
                    HandleSkinPick(state, ArgAt(args, 1));
                    break;
                }

                case "pkskinback":
                {
                    if (state.Picker != null)
                    {
                        state.Picker.SkinItem = null;
                        state.Picker.SkinSearch = "";
                        state.Picker.SkinPage = 0;
                    }

                    break;
                }

                case "pkskinsearch":
                {
                    if (state.Picker != null)
                    {
                        state.Picker.SkinSearch = JoinFrom(args, 1);
                        state.Picker.SkinPage = 0;
                    }

                    break;
                }

                case "pkskinpage":
                {
                    if (state.Picker != null && int.TryParse(ArgAt(args, 1), out var skinPage))
                    {
                        state.Picker.SkinPage = Mathf.Max(0, skinPage);
                    }

                    break;
                }

                case "pkcancel":
                {
                    state.Picker = null;
                    break;
                }

                case "mapadd":
                {
                    var mapId = ArgAt(args, 1);
                    if (mapId != null && Maps.ContainsKey(mapId))
                    {
                        state.Picker = new PickerState { Target = PickTarget.MapEntry, MapId = mapId };
                    }

                    break;
                }

                case "mapset":
                {
                    var mapId = ArgAt(args, 1);
                    var shortName = ArgAt(args, 2);
                    if (mapId != null && shortName != null && Maps.TryGetValue(mapId, out var mapDef))
                    {
                        if (TryNum(JoinFrom(args, 3), out var value))
                        {
                            var map = (JObject)Sec(state.Config, mapDef.Section)[mapDef.Key];
                            map[shortName] = Mathf.Clamp(value, mapDef.Min, mapDef.Max);
                            state.Dirty = true;
                        }
                    }

                    break;
                }

                case "mapdel":
                {
                    var mapId = ArgAt(args, 1);
                    var shortName = ArgAt(args, 2);
                    if (mapId != null && shortName != null && Maps.TryGetValue(mapId, out var mapDef))
                    {
                        var map = (JObject)Sec(state.Config, mapDef.Section)[mapDef.Key];
                        map.Remove(shortName);
                        state.Dirty = true;
                    }

                    break;
                }

                case "mappage":
                {
                    var mapId = ArgAt(args, 1);
                    if (mapId != null && int.TryParse(ArgAt(args, 2), out var page))
                    {
                        state.MapPages[mapId] = Mathf.Max(0, page);
                    }

                    break;
                }

                case "permset":
                {
                    if (int.TryParse(ArgAt(args, 1), out var index) && TryNum(JoinFrom(args, 2), out var value))
                    {
                        var profiles = (JArray)Sec(state.Config, SecSpeed)[KeySpeedByPermission];
                        if (index >= 0 && index < profiles.Count && profiles[index] is JObject profile)
                        {
                            profile["Recycle time multiplier"] = Mathf.Clamp(value, 0f, 100f);
                            state.Dirty = true;
                        }
                    }

                    break;
                }

                case "permdel":
                {
                    if (int.TryParse(ArgAt(args, 1), out var index))
                    {
                        var profiles = (JArray)Sec(state.Config, SecSpeed)[KeySpeedByPermission];
                        if (index >= 0 && index < profiles.Count)
                        {
                            profiles.RemoveAt(index);
                            state.Dirty = true;
                        }
                    }

                    break;
                }

                case "permadd":
                {
                    var suffix = JoinFrom(args, 1);
                    if (!string.IsNullOrWhiteSpace(suffix))
                    {
                        var profiles = (JArray)Sec(state.Config, SecSpeed)[KeySpeedByPermission];
                        profiles.Add(new JObject
                        {
                            ["Permission suffix"] = suffix.Trim().ToLowerInvariant(),
                            ["Recycle time multiplier"] = 1f,
                        });

                        state.Dirty = true;
                        state.Status = "New speed permission staged. It registers when Recycle Manager reloads.";
                        state.StatusColor = ColTextDim;
                    }

                    break;
                }

                case "save":
                {
                    SaveAndApply(player, state, force: false);
                    break;
                }

                case "saveforce":
                {
                    SaveAndApply(player, state, force: true);
                    break;
                }

                case "revert":
                {
                    var config = ReadTargetConfig(out var error);
                    if (config == null)
                    {
                        state.Status = error;
                        state.StatusColor = ColRed;
                    }
                    else
                    {
                        state.Config = config;
                        state.DiskStamp = DiskStamp();
                        state.Dirty = false;
                        state.ConflictArmed = false;
                        state.Edit = null;
                        state.Picker = null;
                        state.Status = "Reloaded from disk. Staged edits discarded.";
                        state.StatusColor = ColTextDim;
                    }

                    break;
                }
            }

            Draw(player, state);
        }

        private void HandlePick(UiState state, string shortName)
        {
            var picker = state.Picker;
            if (picker == null || string.IsNullOrEmpty(shortName))
                return;

            var definition = FindDefinition(shortName);
            if (definition == null)
                return;

            // A skin target is two steps: this pick only chooses which item's skins to show.
            if (picker.IsSkinBrowse)
            {
                picker.SkinItem = definition.shortname;
                picker.SkinSearch = "";
                picker.SkinPage = 0;
                return;
            }

            switch (picker.Target)
            {
                case PickTarget.NewEntryItem:
                {
                    var edit = new EntryEdit
                    {
                        IsNew = true,
                        KeyType = KeyType.Item,
                        ShortName = definition.shortname,
                        Mode = OutputMode.CustomOutput,
                        Products = VanillaOutput(definition),
                    };

                    if (edit.Products.Count == 0)
                    {
                        edit.Error = "No blueprint, so vanilla returns nothing. Add products to make it recyclable.";
                    }

                    // An item already in the list should open its existing entry, not silently
                    // shadow it with a new one.
                    if (RestrictContains(state.Config, KeyType.Item, definition.shortname)
                        || OverrideGet(state.Config, KeyType.Item, definition.shortname) != null)
                    {
                        edit = LoadEntry(state.Config, KeyType.Item, definition.shortname);
                        edit.Error = "This item already had an entry, so it was opened for editing.";
                    }

                    state.Edit = edit;
                    break;
                }

                case PickTarget.EntryItem:
                {
                    if (state.Edit != null)
                    {
                        state.Edit.ShortName = definition.shortname;
                        state.Edit.Error = "";
                    }

                    break;
                }

                case PickTarget.AddProduct:
                {
                    if (state.Edit != null && state.Edit.Products.Count < MaxOutputProducts)
                    {
                        var vanilla = VanillaOutput(FindDefinition(state.Edit.ShortName))
                            .FirstOrDefault(p => string.Equals(p.ShortName, definition.shortname, StringComparison.OrdinalIgnoreCase));

                        state.Edit.Products.Add(new OutProduct
                        {
                            ShortName = definition.shortname,
                            Amount = vanilla?.Amount ?? 1f,
                        });

                        state.Edit.Error = "";
                    }

                    break;
                }

                case PickTarget.ReplaceProduct:
                {
                    if (state.Edit != null && picker.ProductIndex >= 0
                        && picker.ProductIndex < state.Edit.Products.Count)
                    {
                        state.Edit.Products[picker.ProductIndex].ShortName = definition.shortname;
                        state.Edit.Error = "";
                    }

                    break;
                }

                case PickTarget.MapEntry:
                {
                    if (Maps.TryGetValue(picker.MapId, out var mapDef))
                    {
                        var map = (JObject)Sec(state.Config, mapDef.Section)[mapDef.Key];
                        if (map[definition.shortname] == null)
                        {
                            map[definition.shortname] = mapDef.Default;
                            state.Dirty = true;
                        }
                    }

                    break;
                }
            }

            state.Picker = null;
        }

        private void HandleSkinPick(UiState state, string raw)
        {
            var picker = state.Picker;
            if (picker == null || state.Edit == null || !ulong.TryParse(raw, out var skinId))
                return;

            switch (picker.Target)
            {
                case PickTarget.EntrySkin:
                    state.Edit.SkinId = skinId;
                    state.Edit.Error = "";
                    break;

                case PickTarget.ProductSkin:
                    if (picker.ProductIndex < 0 || picker.ProductIndex >= state.Edit.Products.Count)
                        return;

                    state.Edit.Products[picker.ProductIndex].SkinId = skinId;
                    state.Edit.Error = "";
                    break;

                default:
                    return;
            }

            // Resolve it now so the editor header is filled in by the time the picker closes.
            GetSkin(skinId);
            state.Picker = null;
        }

        private void ApplySetting(UiState state, string id, string raw)
        {
            if (id == null || !Settings.TryGetValue(id, out var setting) || setting.IsBool)
                return;

            if (!TryNum(raw, out var value))
                return;

            Sec(state.Config, setting.Section)[setting.Key] = Mathf.Clamp(value, setting.Min, setting.Max);
            state.Dirty = true;
        }

        private void ToggleSetting(UiState state, string id)
        {
            if (id == null || !Settings.TryGetValue(id, out var setting) || !setting.IsBool)
                return;

            var section = Sec(state.Config, setting.Section);
            var current = section[setting.Key] != null && section[setting.Key].Type == JTokenType.Boolean
                && section.Value<bool>(setting.Key);

            section[setting.Key] = !current;
            state.Dirty = true;
        }

        private void SaveAndApply(BasePlayer player, UiState state, bool force)
        {
            var stamp = DiskStamp();
            if (!force && state.DiskStamp != DateTime.MinValue && stamp != state.DiskStamp)
            {
                state.ConflictArmed = true;
                state.Status = "The config changed on disk since you opened this. Press again to overwrite, or Revert.";
                state.StatusColor = ColAmber;
                return;
            }

            if (!WriteTargetConfig(state.Config, out var error))
            {
                state.Status = error;
                state.StatusColor = ColRed;
                return;
            }

            state.Dirty = false;
            state.ConflictArmed = false;
            state.DiskStamp = DiskStamp();
            state.Status = "Saved. Reloading Recycle Manager...";
            state.StatusColor = ColGreen;

            ReloadTargetPlugin();

            timer.Once(3f, () =>
            {
                if (player == null || !player.IsConnected)
                    return;

                var live = GetState(player);
                if (live == null || live != state)
                    return;

                if (plugins.Find(TargetPluginName) == null)
                {
                    live.Status = "Recycle Manager did not come back. Check the Oxide log for a compile error.";
                    live.StatusColor = ColRed;
                }
                else
                {
                    live.Status = "Saved and applied.";
                    live.StatusColor = ColGreen;
                    live.DiskStamp = DiskStamp();
                }

                Draw(player, live);
            });
        }

        #endregion

        #region CUI helpers

        private int _uid;

        private string NextName()
        {
            return "RMUI.e" + (++_uid);
        }

        private static string S(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static CuiRectTransformComponent Rect(float x, float y, float w, float h)
        {
            return new CuiRectTransformComponent
            {
                AnchorMin = "0 0",
                AnchorMax = "0 0",
                OffsetMin = $"{S(x)} {S(y)}",
                OffsetMax = $"{S(x + w)} {S(y + h)}",
            };
        }

        private string AddPanel(CuiElementContainer c, string parent, float x, float y, float w, float h,
            string color, string name = null)
        {
            var id = name ?? NextName();
            c.Add(new CuiElement
            {
                Parent = parent,
                Name = id,
                Components =
                {
                    new CuiImageComponent { Color = color },
                    Rect(x, y, w, h),
                },
            });

            return id;
        }

        private string AddCard(CuiElementContainer c, string parent, string command,
            float x, float y, float w, float h, string color)
        {
            var id = NextName();
            c.Add(new CuiElement
            {
                Parent = parent,
                Name = id,
                Components =
                {
                    new CuiButtonComponent { Color = color, Command = command },
                    Rect(x, y, w, h),
                },
            });

            return id;
        }

        private void AddText(CuiElementContainer c, string parent, string text, float x, float y, float w, float h,
            int size, string color, TextAnchor align = TextAnchor.MiddleLeft)
        {
            c.Add(new CuiElement
            {
                Parent = parent,
                Name = NextName(),
                Components =
                {
                    new CuiTextComponent
                    {
                        Text = text ?? "",
                        FontSize = size,
                        Color = color,
                        Align = align,
                        VerticalOverflow = VerticalWrapMode.Overflow,
                        BlocksRaycast = false,
                    },
                    Rect(x, y, w, h),
                },
            });
        }

        private void AddButton(CuiElementContainer c, string parent, string text, string command,
            float x, float y, float w, float h, string color, string textColor = ColText, int size = 12)
        {
            var id = NextName();
            c.Add(new CuiElement
            {
                Parent = parent,
                Name = id,
                Components =
                {
                    new CuiButtonComponent { Color = color, Command = command },
                    Rect(x, y, w, h),
                },
            });

            AddText(c, id, text, 0, 0, w, h, size, textColor, TextAnchor.MiddleCenter);
        }

        private void AddInput(CuiElementContainer c, string parent, string text, string command,
            float x, float y, float w, float h, int size = 12, int charsLimit = 96,
            TextAnchor align = TextAnchor.MiddleLeft, string bg = ColField)
        {
            var id = AddPanel(c, parent, x, y, w, h, bg);
            c.Add(new CuiElement
            {
                Parent = id,
                Name = NextName(),
                Components =
                {
                    new CuiInputFieldComponent
                    {
                        Text = text ?? "",
                        FontSize = size,
                        Color = ColText,
                        Align = align,
                        CharsLimit = charsLimit,
                        Command = command,
                        NeedsKeyboard = true,
                    },
                    new CuiRectTransformComponent
                    {
                        AnchorMin = "0 0",
                        AnchorMax = "1 1",
                        OffsetMin = "6 0",
                        OffsetMax = "-6 0",
                    },
                },
            });
        }

        private void AddItemIcon(CuiElementContainer c, string parent, ItemDefinition definition, ulong skinId,
            float x, float y, float w, float h)
        {
            if (definition == null)
            {
                var id = AddPanel(c, parent, x, y, w, h, ColField);
                AddText(c, id, "?", 0, 0, w, h, Mathf.RoundToInt(h * 0.5f), ColTextDim, TextAnchor.MiddleCenter);
                return;
            }

            c.Add(new CuiElement
            {
                Parent = parent,
                Name = NextName(),
                Components =
                {
                    new CuiImageComponent { ItemId = definition.itemid, SkinId = skinId, BlocksRaycast = false },
                    Rect(x, y, w, h),
                },
            });
        }

        private static string ModeColor(OutputMode mode)
        {
            switch (mode)
            {
                case OutputMode.NotRecyclable: return ColRed;
                case OutputMode.CustomOutput: return ColAccent;
                default: return ColNeutral;
            }
        }

        private static string ModeLabel(OutputMode mode)
        {
            switch (mode)
            {
                case OutputMode.NotRecyclable: return "Not recyclable";
                case OutputMode.CustomOutput: return "Custom output";
                default: return "Default output";
            }
        }

        private static float GetFloat(JObject config, string section, string key, float fallback = 0f)
        {
            var token = Sec(config, section)?[key];
            if (token == null)
                return fallback;

            return token.Type == JTokenType.Float || token.Type == JTokenType.Integer
                ? token.Value<float>()
                : fallback;
        }

        private static bool GetBool(JObject config, string section, string key)
        {
            var token = Sec(config, section)?[key];
            return token != null && token.Type == JTokenType.Boolean && token.Value<bool>();
        }

        #endregion

        #region Frame

        private void Draw(BasePlayer player, UiState state)
        {
            var c = new CuiElementContainer();

            c.Add(new CuiElement
            {
                Parent = "Overlay",
                Name = UiRoot,
                DestroyUi = UiRoot,
                Components =
                {
                    new CuiImageComponent { Color = ColShade },
                    new CuiRectTransformComponent { AnchorMin = "0 0", AnchorMax = "1 1" },
                },
            });

            var win = NextName();
            c.Add(new CuiElement
            {
                Parent = UiRoot,
                Name = win,
                Components =
                {
                    new CuiImageComponent { Color = ColWindow },
                    new CuiRectTransformComponent
                    {
                        AnchorMin = "0.5 0.5",
                        AnchorMax = "0.5 0.5",
                        OffsetMin = $"{S(-WinW / 2f)} {S(-WinH / 2f)}",
                        OffsetMax = $"{S(WinW / 2f)} {S(WinH / 2f)}",
                    },
                },
            });

            DrawTitleBar(c, win, state);
            DrawTabs(c, win, state);
            DrawFooter(c, win, state);

            var content = AddPanel(c, win, Pad, ContentY, ContentW, ContentH, ColPanel);

            // A modal covers the tab behind it, and the whole window is one console command
            // that the client drops above 100000 bytes. Everything hidden is therefore skipped,
            // which keeps the worst-case payload at roughly half the limit.
            var modalOpen = state.Edit != null || state.Picker != null;

            if (!modalOpen)
            {
                switch (state.Tab)
                {
                    case Tab.Overrides:
                        DrawOverridesTab(c, content, state);
                        break;
                    case Tab.Speed:
                        DrawSpeedTab(c, content, state);
                        break;
                    case Tab.Efficiency:
                        DrawEfficiencyTab(c, content, state);
                        break;
                    case Tab.Stages:
                        DrawStagesTab(c, content, state);
                        break;
                    case Tab.Multipliers:
                        DrawMultipliersTab(c, content, state);
                        break;
                    default:
                        DrawGeneralTab(c, content, state);
                        break;
                }
            }

            if (state.Picker != null)
            {
                DrawPicker(c, win, state);
            }
            else if (state.Edit != null)
            {
                DrawEditor(c, win, state);
            }

            // The root carries DestroyUi = UiRoot, so the old window goes in the same packet.
            CuiHelper.AddUi(player, c);
        }

        private void DrawTitleBar(CuiElementContainer c, string win, UiState state)
        {
            var y = WinH - TitleH;
            var bar = AddPanel(c, win, 0, y, WinW, TitleH, ColBar);

            AddText(c, bar, "Recycle Manager", 16, 0, 300, TitleH, 17, ColText);

            var loaded = plugins.Find(TargetPluginName) != null;
            AddText(c, bar, loaded ? "plugin loaded" : "plugin NOT loaded", 190, 0, 200, TitleH, 11,
                loaded ? ColTextDim : ColRed);

            if (state.Dirty)
            {
                var badge = AddPanel(c, bar, WinW - 220, 10, 110, 20, ColAmber);
                AddText(c, badge, "UNSAVED", 0, 0, 110, 20, 11, "0.1 0.1 0.1 1", TextAnchor.MiddleCenter);
            }

            AddButton(c, bar, "X", "recyclemanagerui close", WinW - 44, 8, 32, 24, ColRed, ColText, 13);
        }

        private void DrawTabs(CuiElementContainer c, string win, UiState state)
        {
            var y = WinH - TitleH - TabH;
            var bar = AddPanel(c, win, 0, y, WinW, TabH, ColWindow);

            var labels = new[]
            {
                new KeyValuePair<Tab, string>(Tab.General, "General"),
                new KeyValuePair<Tab, string>(Tab.Overrides, "Overrides"),
                new KeyValuePair<Tab, string>(Tab.Speed, "Speed"),
                new KeyValuePair<Tab, string>(Tab.Stages, "Grid stages"),
                new KeyValuePair<Tab, string>(Tab.Multipliers, "Multipliers"),
            };

            var x = Pad;
            foreach (var pair in labels)
            {
                var active = state.Tab == pair.Key;
                AddButton(c, bar, pair.Value, $"recyclemanagerui tab {pair.Key}", x, 4, 140, TabH - 8,
                    active ? ColAccent : ColCard, active ? ColText : ColTextDim, 13);
                x += 146;
            }
        }

        private void DrawFooter(CuiElementContainer c, string win, UiState state)
        {
            var bar = AddPanel(c, win, 0, 0, WinW, FootH, ColBar);

            AddText(c, bar, state.Status, 16, 0, WinW - 400, FootH, 12, state.StatusColor);

            AddButton(c, bar, "Revert", "recyclemanagerui revert", WinW - 330, 9, 100, 26, ColNeutral, ColText, 12);

            var saveLabel = state.ConflictArmed ? "Overwrite and apply" : "Save and apply";
            var saveCommand = state.ConflictArmed ? "recyclemanagerui saveforce" : "recyclemanagerui save";
            AddButton(c, bar, saveLabel, saveCommand, WinW - 220, 9, 204, 26,
                state.ConflictArmed ? ColAmber : (state.Dirty ? ColGreen : ColNeutral),
                state.ConflictArmed ? "0.1 0.1 0.1 1" : ColText, 13);
        }

        #endregion

        #region Setting rows

        private const float RowH = 46f;

        private void DrawSettingRow(CuiElementContainer c, string parent, UiState state, string id,
            float x, float y, float w)
        {
            if (!Settings.TryGetValue(id, out var setting))
                return;

            var row = AddPanel(c, parent, x, y, w, RowH - 6, ColCard);

            AddText(c, row, setting.Label, 12, (RowH - 6) / 2f - 2, 300, 20, 13, ColText);
            AddText(c, row, setting.Hint, 12, 4, 400, 16, 10, ColTextDim);

            if (setting.IsBool)
            {
                var on = GetBool(state.Config, setting.Section, setting.Key);
                AddButton(c, row, on ? "ON" : "OFF", $"recyclemanagerui toggle {id}", w - 92, 8, 80, 24,
                    on ? ColGreen : ColNeutral, ColText, 12);
            }
            else
            {
                var value = GetFloat(state.Config, setting.Section, setting.Key);
                AddInput(c, row, FmtNum(value), $"recyclemanagerui set {id}", w - 122, 8, 110, 24, 13, 12,
                    TextAnchor.MiddleCenter);
            }
        }

        private void DrawGeneralTab(CuiElementContainer c, string content, UiState state)
        {
            var top = ContentH - 14;

            AddText(c, content, "General", 16, top - 22, 400, 22, 15, ColText);
            top -= 34;

            DrawSettingRow(c, content, state, "editui", 16, top - (RowH - 6), ContentW - 32);
            top -= RowH;

            AddText(c, content, "Where this UI writes", 16, top - 24, 400, 22, 15, ColText);
            top -= 32;

            var info = AddPanel(c, content, 16, top - 108, ContentW - 32, 104, ColCard);
            AddText(c, info, $"Config file: {ConfigPathForDisplay()}", 12, 78, 900, 20, 12, ColTextDim);
            AddText(c, info, "Edits are staged in memory. Save and apply writes the file, then reloads Recycle Manager.",
                12, 56, 1000, 20, 12, ColTextDim);
            AddText(c, info, "Recycle Manager reads its config only at load, so the reload is what makes changes take effect.",
                12, 34, 1000, 20, 12, ColTextDim);
            AddText(c, info, "Revert discards staged edits and re-reads the file from disk.",
                12, 12, 1000, 20, 12, ColTextDim);
            top -= 118;

            AddText(c, content, "Current contents", 16, top - 24, 400, 22, 15, ColText);
            top -= 32;

            var rows = BuildRows(state.Config);
            var notRecyclable = rows.Count(r => r.Mode == OutputMode.NotRecyclable);
            var custom = rows.Count(r => r.Mode == OutputMode.CustomOutput);
            var speedMap = ((JObject)Sec(state.Config, SecSpeed)[KeySpeedByShortName]).Count;
            var stackMap = ((JObject)Sec(state.Config, SecMaxItems)[KeyStackByShortName]).Count;
            var outMap = ((JObject)Sec(state.Config, SecOutputMult)[KeyOutMultByShortName]).Count;
            var perms = ((JArray)Sec(state.Config, SecSpeed)[KeySpeedByPermission]).Count;

            var stats = new[]
            {
                $"Not recyclable entries: {notRecyclable}",
                $"Custom output entries: {custom}",
                $"Per-item recycle time multipliers: {speedMap}",
                $"Per-item stack percents: {stackMap}",
                $"Per-item output multipliers: {outMap}",
                $"Speed permission profiles: {perms}",
            };

            var statPanel = AddPanel(c, content, 16, top - 92, ContentW - 32, 88, ColCard);
            for (var i = 0; i < stats.Length; i++)
            {
                var col = i % 2;
                var line = i / 2;
                AddText(c, statPanel, stats[i], 12 + col * 480, 62 - line * 24, 470, 20, 12, ColTextDim);
            }
        }

        private void DrawEfficiencyTab(CuiElementContainer c, string content, UiState state)
        {
            var top = ContentH - 14;

            AddText(c, content, "Recycle efficiency", 16, top - 22, 400, 22, 15, ColText);
            AddText(c, content, "Fraction of an item's ingredients returned. Vanilla green without grid power is 0.5.",
                220, top - 22, 700, 22, 11, ColTextDim);
            AddText(c, content, "Items with a custom output override ignore these values entirely.",
                640, top - 22, 430, 22, 11, ColAmber);
            top -= 34;

            foreach (var id in new[] { "eff.on", "eff.yellow", "eff.greenoff", "eff.greenon", "eff.red" })
            {
                DrawSettingRow(c, content, state, id, 16, top - (RowH - 6), ContentW - 32);
                top -= RowH;
            }

            if (!GetBool(state.Config, SecEfficiency, "Enabled"))
            {
                AddText(c, content, "Efficiency is switched off, so these values are ignored at runtime.",
                    16, top - 26, 800, 22, 12, ColAmber);
            }
        }

        #endregion

        #region Grid stages tab

        private void DrawStagesTab(CuiElementContainer c, string content, UiState state)
        {
            var top = ContentH - 14;
            var currentStage = PowergridManager.GetCurrentStage(true);
            var stageCount = PowergridStageConfig.instance != null ? PowergridStageConfig.instance.GetNumberOfStages() : 4;

            AddText(c, content, "Settings by grid stage", 16, top - 22, 300, 22, 15, ColText);
            AddText(c, content,
                $"Heavy fuses in the power plant set one grid stage for the whole map. Grid stage now: {currentStage}/{stageCount}. " +
                "Blank cells are vanilla.",
                220, top - 22, 840, 22, 11, ColTextDim);
            top -= 34;

            var halfW = (ContentW - 48) / 2f;
            DrawSettingRow(c, content, state, "stages.on", 16, top - (RowH - 6), halfW);
            DrawSettingRow(c, content, state, "banner.on", 32 + halfW, top - (RowH - 6), halfW);
            top -= RowH;

            var enabled = GetBool(state.Config, SecStages, "Enabled");
            if (!enabled && LegacyRatesActive(state.Config))
            {
                AddText(c, content, "Switched off, and older per-recycler speed/efficiency values are still in use. Move them into this table to see and edit them here:",
                    16, top - 20, 860, 18, 11, ColAmber);
                AddButton(c, content, "Move into table", "recyclemanagerui stagemigrate", ContentW - 176, top - 21, 160, 20, ColAmber, "0.1 0.1 0.1 1", 11);
            }
            else if (!enabled)
            {
                AddText(c, content, "Switched off: every recycler runs at vanilla rates, whatever is set below.",
                    16, top - 20, 900, 18, 11, ColAmber);
            }

            top -= 22;

            var gap = 12f;
            var colW = (ContentW - 32 - gap * 2) / 3f;
            for (var i = 0; i < StageTypes.Length; i++)
            {
                DrawStageColumn(c, content, state, StageTypes[i], 16 + i * (colW + gap), 8, colW, top - 8, currentStage);
            }
        }

        private void DrawStageColumn(CuiElementContainer c, string parent, UiState state, string type,
            float x, float y, float w, float h, int currentStage)
        {
            var panel = AddPanel(c, parent, x, y, w, h, ColCard);

            string title, hint;
            switch (type)
            {
                case "Yellow":
                    title = "Yellow (safe zones)";
                    hint = "Outpost, Bandit Camp";
                    break;
                case "Red":
                    title = "Red";
                    hint = "Vanilla: runs only at stage 4";
                    break;
                default:
                    title = "Green (monuments)";
                    hint = "Vanilla: 60% from stage 2, 4.5 s at stage 4";
                    break;
            }

            AddText(c, panel, title, 10, h - 26, w - 20, 22, 13, ColText);
            AddText(c, panel, hint, 10, h - 44, w - 20, 18, 10, ColTextDim);

            const float colStage = 8f, colRun = 62f, colTime = 156f, colEff = 228f, colReset = 300f;
            var headY = h - 66;
            AddText(c, panel, "Stage", colStage, headY, 52, 18, 10, ColTextDim);
            AddText(c, panel, "Can run", colRun, headY, 88, 18, 10, ColTextDim, TextAnchor.MiddleCenter);
            AddText(c, panel, "Seconds", colTime, headY, 66, 18, 10, ColTextDim, TextAnchor.MiddleCenter);
            AddText(c, panel, "Efficiency", colEff, headY, 66, 18, 10, ColTextDim, TextAnchor.MiddleCenter);

            var rowsTop = headY - 4;
            var rowStride = Mathf.Min(64f, (rowsTop - 6) / StageCount);
            var rowH = rowStride - 4;

            for (var stage = 0; stage < StageCount; stage++)
            {
                var entry = StageEntry(state.Config, type, stage);
                var canRun = StageBool(entry, KeyStageCanRun);
                var time = StageFloat(entry, KeyStageTime);
                var efficiency = StageFloat(entry, KeyStageEfficiency);
                var changed = canRun != null || time != null || efficiency != null;

                var rowY = rowsTop - (stage + 1) * rowStride;
                var row = AddPanel(c, panel, 4, rowY, w - 8, rowH, stage == currentStage ? ColAccentDim : ColCardAlt);

                AddText(c, row, $"Stage {stage}", colStage - 4, rowH / 2f - 2, 60, 20, 12, changed ? ColAmber : ColText);
                if (stage == currentStage)
                {
                    AddText(c, row, "now", colStage - 4, 4, 60, 14, 9, ColText);
                }

                VanillaStageStats(StageRecyclerType(type), stage, out _, out _, out var vanillaCanRun);
                string runLabel, runColor;
                if (canRun == null)
                {
                    runLabel = vanillaCanRun ? "vanilla: yes" : "vanilla: no";
                    runColor = ColNeutral;
                }
                else
                {
                    runLabel = canRun.Value ? "Yes" : "No";
                    runColor = canRun.Value ? ColGreen : ColRed;
                }

                var fieldY = rowH - 28;
                AddButton(c, row, runLabel, $"recyclemanagerui stagerun {type} {stage}", colRun - 4, fieldY, 88, 24,
                    runColor, ColText, 11);

                var defaultTime = StageDefaultTime(state.Config, type, stage, out var timeSource);
                AddInput(c, row, time != null ? FmtNum(time.Value) : "", $"recyclemanagerui stageset {type} {stage} time",
                    colTime - 4, fieldY, 66, 24, 12, 8, TextAnchor.MiddleCenter);
                AddText(c, row, time != null ? "set here" : $"{FmtNum(defaultTime)} s {timeSource}",
                    colTime - 10, 2, 78, 14, 9, ColTextDim, TextAnchor.MiddleCenter);

                var defaultEfficiency = StageDefaultEfficiency(state.Config, type, stage, out var efficiencySource);
                AddInput(c, row, efficiency != null ? FmtNum(efficiency.Value) : "", $"recyclemanagerui stageset {type} {stage} eff",
                    colEff - 4, fieldY, 66, 24, 12, 8, TextAnchor.MiddleCenter);
                AddText(c, row, efficiency != null
                        ? $"= {FmtNum(efficiency.Value * 100f)}%"
                        : $"{FmtNum(defaultEfficiency * 100f)}% {efficiencySource}",
                    colEff - 10, 2, 78, 14, 9, ColTextDim, TextAnchor.MiddleCenter);

                if (changed)
                {
                    AddButton(c, row, "X", $"recyclemanagerui stagereset {type} {stage}", colReset - 4, fieldY, 24, 24,
                        ColRed, ColText, 11);
                }
            }
        }

        #endregion

        #region Map editor (item -> number)

        private void DrawMapEditor(CuiElementContainer c, string parent, UiState state, string mapId,
            float x, float y, float w, float h)
        {
            if (!Maps.TryGetValue(mapId, out var mapDef))
                return;

            var panel = AddPanel(c, parent, x, y, w, h, ColCard);
            var map = (JObject)Sec(state.Config, mapDef.Section)[mapDef.Key];

            AddText(c, panel, mapDef.Title, 10, h - 26, w - 130, 22, 12, ColText);
            AddButton(c, panel, "+ Add item", $"recyclemanagerui mapadd {mapId}", w - 112, h - 27, 102, 22, ColAccent, ColText, 11);

            var entries = map.Properties().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();

            const float rowH = 26f;
            const float rowStride = 29f;
            var listTop = h - 34f;
            var listBottom = 30f;
            var rowCount = Mathf.Max(1, Mathf.FloorToInt((listTop - listBottom) / rowStride));
            var pages = Mathf.Max(1, Mathf.CeilToInt(entries.Count / (float)rowCount));

            var page = state.MapPages.TryGetValue(mapId, out var stored) ? stored : 0;
            page = Mathf.Clamp(page, 0, pages - 1);

            if (entries.Count == 0)
            {
                AddText(c, panel, "Nothing here yet. Every item uses the seconds from the Grid stages tab.",
                    10, listTop - 26, w - 20, 22, 11, ColTextDim);
            }

            for (var i = 0; i < rowCount; i++)
            {
                var index = page * rowCount + i;
                if (index >= entries.Count)
                    break;

                var property = entries[index];
                var definition = FindDefinition(property.Name);
                var rowY = listTop - (i + 1) * rowStride + (rowStride - rowH);
                var row = AddPanel(c, panel, 8, rowY, w - 16, rowH, ColCardAlt);

                AddItemIcon(c, row, definition, 0, 3, 2, 22, 22);

                var label = definition != null ? DisplayNameOf(definition) : property.Name + "  (unknown item)";
                AddText(c, row, label, 30, 0, w - 200, rowH, 11,
                    definition != null ? ColText : ColRed);

                var value = property.Value.Type == JTokenType.Float || property.Value.Type == JTokenType.Integer
                    ? property.Value.Value<float>()
                    : mapDef.Default;

                AddInput(c, row, FmtNum(value), $"recyclemanagerui mapset {mapId} {property.Name}",
                    w - 132, 2, 64, rowH - 4, 11, 10, TextAnchor.MiddleCenter);
                AddText(c, row, mapDef.ValueLabel, w - 64, 0, 20, rowH, 11, ColTextDim, TextAnchor.MiddleCenter);
                AddButton(c, row, "X", $"recyclemanagerui mapdel {mapId} {property.Name}", w - 42, 2, 26, rowH - 4,
                    ColRed, ColText, 11);
            }

            if (pages > 1)
            {
                AddButton(c, panel, "<", $"recyclemanagerui mappage {mapId} {page - 1}", 10, 6, 26, 20, ColNeutral, ColText, 11);
                AddText(c, panel, $"{page + 1} / {pages}   ({entries.Count} items)", 42, 6, 200, 20, 11, ColTextDim);
                AddButton(c, panel, ">", $"recyclemanagerui mappage {mapId} {page + 1}", w - 36, 6, 26, 20, ColNeutral, ColText, 11);
            }
            else
            {
                AddText(c, panel, $"{entries.Count} items", 10, 6, 200, 20, 11, ColTextDim);
            }
        }

        #endregion

        #region Speed tab

        private void DrawSpeedTab(CuiElementContainer c, string content, UiState state)
        {
            var top = ContentH - 14;

            AddText(c, content, "Speed modifiers", 16, top - 22, 300, 22, 15, ColText);
            AddText(c, content, "These multiply the seconds per cycle set on the Grid stages tab (0.5 = twice as fast, 0 = instant).",
                190, top - 22, 860, 22, 11, ColTextDim);
            top -= 34;

            DrawSettingRow(c, content, state, "speed.on", 16, top - (RowH - 6), ContentW - 32);
            top -= RowH;

            if (!GetBool(state.Config, SecSpeed, "Enabled"))
            {
                AddText(c, content, "Switched off, so neither list below is used.",
                    16, top - 22, 800, 20, 11, ColAmber);
            }

            top -= 26;

            var columnH = top - 8;
            var columnW = (ContentW - 48) / 2f;

            DrawPermissionProfiles(c, content, state, 16, 8, columnW, columnH);
            DrawMapEditor(c, content, state, "speedmult", 32 + columnW, 8, columnW, columnH);
        }

        private void DrawPermissionProfiles(CuiElementContainer c, string content, UiState state,
            float x, float y, float w, float h)
        {
            var panel = AddPanel(c, content, x, y, w, h, ColCard);
            var profiles = (JArray)Sec(state.Config, SecSpeed)[KeySpeedByPermission];

            AddText(c, panel, "Time multiplier by permission", 10, h - 26, w - 20, 22, 12, ColText);
            AddText(c, panel, "Grants recyclemanager.speed.<suffix>. Later rows win over earlier ones.",
                10, h - 44, w - 20, 18, 10, ColTextDim);

            const float rowH = 26f;
            const float rowStride = 29f;
            var listTop = h - 48f;
            var listBottom = 40f;
            var rowCount = Mathf.Max(1, Mathf.FloorToInt((listTop - listBottom) / rowStride));

            for (var i = 0; i < rowCount && i < profiles.Count; i++)
            {
                var profile = profiles[i] as JObject;
                if (profile == null)
                    continue;

                var suffix = profile.Value<string>("Permission suffix") ?? "";
                var multiplier = profile["Recycle time multiplier"] != null
                    ? profile.Value<float>("Recycle time multiplier")
                    : 1f;

                var rowY = listTop - (i + 1) * rowStride + (rowStride - rowH);
                var row = AddPanel(c, panel, 8, rowY, w - 16, rowH, ColCardAlt);

                AddText(c, row, $"recyclemanager.speed.{suffix}", 8, 0, w - 190, rowH, 11, ColText);
                AddInput(c, row, FmtNum(multiplier), $"recyclemanagerui permset {i}", w - 132, 2, 64, rowH - 4, 11, 10,
                    TextAnchor.MiddleCenter);
                AddText(c, row, "x", w - 64, 0, 20, rowH, 11, ColTextDim, TextAnchor.MiddleCenter);
                AddButton(c, row, "X", $"recyclemanagerui permdel {i}", w - 42, 2, 26, rowH - 4, ColRed, ColText, 11);
            }

            if (profiles.Count > rowCount)
            {
                AddText(c, panel, $"{profiles.Count - rowCount} more not shown, the window is too short.",
                    10, 30, w - 20, 18, 10, ColAmber);
            }

            AddText(c, panel, "New suffix", 10, 6, 70, 22, 11, ColTextDim);
            AddInput(c, panel, "", "recyclemanagerui permadd", 78, 6, w - 88, 22, 11, 32);
        }

        #endregion

        #region Multipliers tab

        private void DrawMultipliersTab(CuiElementContainer c, string content, UiState state)
        {
            var top = ContentH - 14;

            AddText(c, content, "Stack size and output multipliers", 16, top - 22, 400, 22, 15, ColText);
            AddText(c, content, "Output multipliers apply to vanilla output only. Custom overrides are used verbatim.",
                420, top - 22, 640, 22, 11, ColAmber);
            top -= 34;

            DrawSettingRow(c, content, state, "stack.default", 16, top - (RowH - 6), (ContentW - 48) / 2f);
            DrawSettingRow(c, content, state, "out.default", 32 + (ContentW - 48) / 2f, top - (RowH - 6),
                (ContentW - 48) / 2f);
            top -= RowH + 6;

            var columnH = top - 8;
            var columnW = (ContentW - 48) / 2f;

            DrawMapEditor(c, content, state, "stackpct", 16, 8, columnW, columnH);
            DrawMapEditor(c, content, state, "outmult", 32 + columnW, 8, columnW, columnH);
        }

        #endregion

        #region Overrides tab

        private List<OverrideRow> FilterRows(UiState state, List<OverrideRow> rows)
        {
            IEnumerable<OverrideRow> query = rows;

            switch (state.Filter)
            {
                case OverrideFilter.NotRecyclable:
                    query = query.Where(r => r.Mode == OutputMode.NotRecyclable);
                    break;
                case OverrideFilter.CustomOutput:
                    query = query.Where(r => r.Mode == OutputMode.CustomOutput);
                    break;
                case OverrideFilter.DefaultOutput:
                    query = query.Where(r => r.Mode == OutputMode.DefaultOutput);
                    break;
            }

            if (!string.IsNullOrWhiteSpace(state.Search))
            {
                var q = state.Search.Trim();
                query = query.Where(r =>
                    r.Key.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || r.Label.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || (r.SkinTitle.Length > 0 && r.SkinTitle.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            return query.ToList();
        }

        private void DrawOverridesTab(CuiElementContainer c, string content, UiState state)
        {
            var toolbarY = ContentH - 40;

            AddButton(c, content, "+ Item override", "recyclemanagerui ovnew", 12, toolbarY, 132, 28, ColGreen, ColText, 12);
            AddButton(c, content, "+ Skin ID", "recyclemanagerui ovnewkey Skin", 150, toolbarY, 92, 28, ColNeutral, ColText, 11);
            AddButton(c, content, "+ Display name", "recyclemanagerui ovnewkey DisplayName", 248, toolbarY, 116, 28, ColNeutral,
                ColText, 11);

            var filters = new[]
            {
                new KeyValuePair<OverrideFilter, string>(OverrideFilter.All, "All"),
                new KeyValuePair<OverrideFilter, string>(OverrideFilter.NotRecyclable, "Not recyclable"),
                new KeyValuePair<OverrideFilter, string>(OverrideFilter.CustomOutput, "Custom output"),
            };

            var fx = 380f;
            foreach (var pair in filters)
            {
                var active = state.Filter == pair.Key;
                AddButton(c, content, pair.Value, $"recyclemanagerui ovfilter {pair.Key}", fx, toolbarY, 108, 28,
                    active ? ColAccent : ColCard, active ? ColText : ColTextDim, 11);
                fx += 112;
            }

            AddText(c, content, "Search", 724, toolbarY, 50, 28, 11, ColTextDim);
            AddInput(c, content, state.Search, "recyclemanagerui ovsearch", 772, toolbarY, 226, 28, 12, 48);
            AddButton(c, content, "Clear", "recyclemanagerui ovsearch", 1004, toolbarY, 60, 28, ColNeutral, ColText, 11);

            var rows = FilterRows(state, BuildRows(state.Config));
            var pages = Mathf.Max(1, Mathf.CeilToInt(rows.Count / (float)GridPageSize));
            state.Page = Mathf.Clamp(state.Page, 0, pages - 1);

            var infoY = ContentH - 66;
            AddText(c, content, rows.Count == 0
                ? "No entries. Use + Item override to add one."
                : $"{rows.Count} entr{(rows.Count == 1 ? "y" : "ies")}", 12, infoY, 500, 20, 12, ColTextDim);

            if (pages > 1)
            {
                AddButton(c, content, "<", $"recyclemanagerui ovpage {state.Page - 1}", ContentW - 190, infoY - 2, 30, 22,
                    ColNeutral, ColText, 11);
                AddText(c, content, $"page {state.Page + 1} / {pages}", ContentW - 154, infoY, 90, 20, 11, ColTextDim,
                    TextAnchor.MiddleCenter);
                AddButton(c, content, ">", $"recyclemanagerui ovpage {state.Page + 1}", ContentW - 58, infoY - 2, 30, 22,
                    ColNeutral, ColText, 11);
            }

            var gridTop = ContentH - 90;
            var startX = 14f;

            for (var i = 0; i < GridPageSize; i++)
            {
                var index = state.Page * GridPageSize + i;
                if (index >= rows.Count)
                    break;

                var row = rows[index];
                var col = i % GridCols;
                var line = i / GridCols;
                var cx = startX + col * (CardW + CardGapX);
                var cy = gridTop - (line + 1) * CardH - line * CardGapY;

                DrawOverrideCard(c, content, row, cx, cy, CardW, CardH);
            }
        }

        private static string ModeTint(OutputMode mode)
        {
            switch (mode)
            {
                case OutputMode.NotRecyclable: return "0.270 0.160 0.150 1";
                case OutputMode.CustomOutput: return "0.160 0.215 0.285 1";
                default: return ColCard;
            }
        }

        private void DrawOverrideCard(CuiElementContainer c, string parent, OverrideRow row,
            float x, float y, float w, float h)
        {
            var card = AddCard(c, parent, $"recyclemanagerui ovopen {row.KeyType} {row.Key}", x, y, w, h, ModeTint(row.Mode));

            var detail = row.Mode == OutputMode.NotRecyclable
                ? "blocked"
                : $"{row.ProductCount} product{(row.ProductCount == 1 ? "" : "s")}";

            // A skin card carries one more line than an item card - the id itself - because the
            // id is the config key an admin has to recognise. The icon shrinks to make room.
            if (row.KeyType == KeyType.Skin)
            {
                AddSkinIcon(c, card, row.SkinId, (w - 38) / 2f, h - 42, 38, 38);

                AddText(c, card, Ellipsize(row.Label, 24), 3, 30, w - 6, 18, 9, ColText, TextAnchor.MiddleCenter);
                AddText(c, card, "skin " + row.Key, 3, 17, w - 6, 14, 8, ColTextDim, TextAnchor.MiddleCenter);
                AddText(c, card, detail, 3, 4, w - 6, 14, 8, ModeColor(row.Mode), TextAnchor.MiddleCenter);
                return;
            }

            AddItemIcon(c, card, row.KeyType == KeyType.Item ? row.Definition : null, 0,
                (w - 42) / 2f, h - 48, 42, 42);

            AddText(c, card, Ellipsize(row.Label, 26), 3, 26, w - 6, 20, 9, ColText, TextAnchor.MiddleCenter);

            if (row.KeyType != KeyType.Item)
            {
                detail = "name \u00b7 " + detail;
            }

            AddText(c, card, detail, 3, 8, w - 6, 18, 8, ModeColor(row.Mode), TextAnchor.MiddleCenter);
        }

        private static string Ellipsize(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max)
                return text ?? "";

            return text.Substring(0, max - 1) + "\u2026";
        }

        #endregion

        #region Entry editor

        private void DrawEditor(CuiElementContainer c, string win, UiState state)
        {
            var edit = state.Edit;

            var shade = AddPanel(c, win, 0, 0, WinW, WinH, ColShade);
            AddButton(c, shade, "", "recyclemanagerui edcancel", 0, 0, WinW, WinH, ColClear);

            const float dw = 760f;
            const float dh = 560f;
            var dialog = AddPanel(c, shade, (WinW - dw) / 2f, (WinH - dh) / 2f, dw, dh, ColWindow);

            var definition = FindDefinition(edit.ShortName);

            // Header.
            var header = AddPanel(c, dialog, 0, dh - 48, dw, 48, ColBar);

            if (edit.KeyType == KeyType.Skin)
            {
                AddSkinIcon(c, header, edit.SkinId, 10, 4, 40, 40);
            }
            else
            {
                AddItemIcon(c, header, definition, 0, 10, 4, 40, 40);
            }

            var title = edit.IsNew ? "New override" : "Edit override";
            AddText(c, header, title, 58, 24, 400, 22, 14, ColText);

            var subtitle = edit.KeyType == KeyType.Item
                ? (definition != null ? $"{DisplayNameOf(definition)}  ({definition.shortname})" : "no item selected")
                : edit.KeyType == KeyType.Skin
                    ? SkinSubtitle(edit.SkinId)
                    : $"display name \"{edit.DisplayName}\"";

            AddText(c, header, subtitle, 58, 4, 600, 20, 11, ColTextDim);
            AddButton(c, header, "X", "recyclemanagerui edcancel", dw - 40, 12, 28, 24, ColRed, ColText, 12);

            // Match-by row.
            var y = dh - 82;
            AddText(c, dialog, "Match by", 12, y, 70, 26, 12, ColTextDim);

            var matchOptions = new[]
            {
                new KeyValuePair<KeyType, string>(KeyType.Item, "Item type"),
                new KeyValuePair<KeyType, string>(KeyType.Skin, "Skin ID"),
                new KeyValuePair<KeyType, string>(KeyType.DisplayName, "Display name"),
            };

            var mx = 88f;
            foreach (var pair in matchOptions)
            {
                var active = edit.KeyType == pair.Key;
                AddButton(c, dialog, pair.Value, $"recyclemanagerui edkeytype {pair.Key}", mx, y, 104, 26,
                    active ? ColAccent : ColCard, active ? ColText : ColTextDim, 11);
                mx += 108;
            }

            // Key detail row.
            y -= 34;
            switch (edit.KeyType)
            {
                case KeyType.Item:
                    AddText(c, dialog, "Item", 12, y, 70, 26, 12, ColTextDim);
                    var itemBox = AddPanel(c, dialog, 88, y, 320, 26, ColField);
                    AddText(c, itemBox, definition != null
                        ? $"{DisplayNameOf(definition)}  ({definition.shortname})"
                        : "none selected", 8, 0, 300, 26, 11, definition != null ? ColText : ColTextDim);
                    AddButton(c, dialog, definition != null ? "Change item" : "Choose item", "recyclemanagerui edpick",
                        414, y, 110, 26, ColAccent, ColText, 11);
                    break;

                case KeyType.Skin:
                    AddText(c, dialog, "Skin ID", 12, y, 70, 26, 12, ColTextDim);
                    AddInput(c, dialog, edit.SkinId == 0 ? "" : edit.SkinId.ToString(CultureInfo.InvariantCulture),
                        "recyclemanagerui edskin", 88, y, 200, 26, 12, 24);

                    AddButton(c, dialog, "\u2315 Browse skins", "recyclemanagerui edskinbrowse", 294, y, 116, 26,
                        ColAccent, ColText, 11);

                    if (edit.SkinId != 0)
                    {
                        AddButton(c, dialog, SkinPending(edit.SkinId) ? "Looking up…" : "Look up",
                            "recyclemanagerui edskinlookup", 416, y, 88, 26, ColNeutral, ColText, 11);
                    }

                    AddText(c, dialog, "Matches any item wearing this workshop skin.", 512, y, 236, 26, 10, ColTextDim);
                    break;

                case KeyType.DisplayName:
                    AddText(c, dialog, "Name", 12, y, 70, 26, 12, ColTextDim);
                    AddInput(c, dialog, edit.DisplayName, "recyclemanagerui eddisplay", 88, y, 320, 26, 12, 64);
                    AddText(c, dialog, "Matches custom items renamed to exactly this.", 414, y, 330, 26, 10, ColTextDim);
                    break;
            }

            // Output mode row.
            y -= 34;
            AddText(c, dialog, "Output", 12, y, 70, 26, 12, ColTextDim);

            var modeOptions = new[]
            {
                new KeyValuePair<OutputMode, string>(OutputMode.NotRecyclable, "Not recyclable"),
                new KeyValuePair<OutputMode, string>(OutputMode.DefaultOutput, "Default output"),
                new KeyValuePair<OutputMode, string>(OutputMode.CustomOutput, "Custom output"),
            };

            var ox = 88f;
            foreach (var pair in modeOptions)
            {
                var active = edit.Mode == pair.Key;
                AddButton(c, dialog, pair.Value, $"recyclemanagerui edmode {pair.Key}", ox, y, 132, 26,
                    active ? ModeColor(pair.Key) : ColCard, active ? ColText : ColTextDim, 11);
                ox += 136;
            }

            // Mode explanation.
            y -= 26;
            string hint;
            switch (edit.Mode)
            {
                case OutputMode.NotRecyclable:
                    hint = "The recycler refuses the item. Stored under Restricted input items.";
                    break;
                case OutputMode.DefaultOutput:
                    hint = "Vanilla behaviour. Saving this deletes the entry, so it leaves the list.";
                    break;
                default:
                    hint = "Exactly these products, ignoring recycler efficiency and the output multipliers. Item condition still scales them.";
                    break;
            }

            AddText(c, dialog, hint, 88, y - 6, dw - 100, 22, 10, ColTextDim);

            if (edit.Mode == OutputMode.CustomOutput)
            {
                DrawProductGrid(c, dialog, edit, dw, y - 34);
            }

            // Footer.
            if (!string.IsNullOrEmpty(edit.Error))
            {
                AddText(c, dialog, edit.Error, 12, 52, dw - 24, 22, 11, ColAmber);
            }

            AddButton(c, dialog, "Save entry", "recyclemanagerui edsave", 12, 12, 150, 30, ColGreen, ColText, 13);

            if (!edit.IsNew)
            {
                AddButton(c, dialog, "Delete entry", "recyclemanagerui eddelete", 170, 12, 150, 30, ColRed, ColText, 13);
            }

            AddButton(c, dialog, "Cancel", "recyclemanagerui edcancel", dw - 122, 12, 110, 30, ColNeutral, ColText, 13);
        }

        private void DrawProductGrid(CuiElementContainer c, string dialog, EntryEdit edit, float dw, float top)
        {
            AddText(c, dialog, $"Output products  ({edit.Products.Count} / {MaxOutputProducts})",
                12, top, 240, 24, 12, ColText);

            AddButton(c, dialog, "Reset to vanilla", "recyclemanagerui edvanilla", dw - 292, top, 130, 24, ColNeutral, ColText, 11);
            AddButton(c, dialog, "+ Add product", "recyclemanagerui edaddout", dw - 154, top, 142, 24, ColAccent, ColText, 11);

            const float pw = 236f;
            const float ph = 120f;
            var gridTop = top - 10;

            for (var slot = 0; slot < MaxOutputProducts; slot++)
            {
                var col = slot % 3;
                var line = slot / 3;
                var px = 12 + col * 250f;
                var py = gridTop - (line + 1) * ph - line * 12f;

                if (slot < edit.Products.Count)
                {
                    DrawProductCard(c, dialog, edit.Products[slot], slot, px, py, pw, ph);
                }
                else if (slot == edit.Products.Count)
                {
                    var empty = AddCard(c, dialog, "recyclemanagerui edaddout", px, py, pw, ph, ColPanel);
                    AddText(c, empty, "+ Add product", 0, 0, pw, ph, 12, ColTextDim, TextAnchor.MiddleCenter);
                }
            }
        }

        private void DrawProductCard(CuiElementContainer c, string dialog, OutProduct product, int index,
            float x, float y, float w, float h)
        {
            var definition = FindDefinition(product.ShortName);
            var card = AddPanel(c, dialog, x, y, w, h, ColCardAlt);

            AddItemIcon(c, card, definition, product.SkinId, 8, h - 60, 52, 52);

            // The amount sits directly under the icon, the way a stack count does in game.
            AddInput(c, card, FmtNum(product.Amount), $"recyclemanagerui edamount {index}", 8, h - 86, 52, 22, 12, 10,
                TextAnchor.MiddleCenter);

            AddText(c, card, product.ShortName, 6, h - 106, 58, 16, 8, ColTextDim, TextAnchor.MiddleCenter);

            var name = definition != null ? DisplayNameOf(definition) : product.ShortName + " (unknown)";
            if (name.Length > 22)
            {
                name = name.Substring(0, 21) + "…";
            }

            AddText(c, card, name, 70, h - 26, 128, 20, 11, definition != null ? ColText : ColRed);
            AddButton(c, card, "X", $"recyclemanagerui edrmout {index}", w - 28, h - 26, 22, 20, ColRed, ColText, 10);

            AddText(c, card, "Name", 70, h - 52, 34, 20, 9, ColTextDim);
            AddInput(c, card, product.DisplayName, $"recyclemanagerui edoutname {index}", 106, h - 52, w - 116, 20, 10, 64);

            AddText(c, card, "Skin", 70, h - 76, 30, 20, 9, ColTextDim);
            AddInput(c, card, product.SkinId == 0 ? "" : product.SkinId.ToString(CultureInfo.InvariantCulture),
                $"recyclemanagerui edoutskin {index}", 102, h - 76, w - 148, 20, 10, 24);
            AddButton(c, card, "\u2315", $"recyclemanagerui edoutskinbrowse {index}", w - 42, h - 76, 32, 20,
                ColAccent, ColText, 11);

            AddButton(c, card, "Change item", $"recyclemanagerui edrepout {index}", 70, 8, 100, 22, ColNeutral, ColText, 10);
        }

        #endregion

        #region Item picker

        private const float PickDialogW = 920f;
        private const float PickDialogH = 520f;

        private void DrawPicker(CuiElementContainer c, string win, UiState state)
        {
            var picker = state.Picker;

            var shade = AddPanel(c, win, 0, 0, WinW, WinH, ColShade);
            AddButton(c, shade, "", "recyclemanagerui pkcancel", 0, 0, WinW, WinH, ColClear);

            const float dw = PickDialogW;
            const float dh = PickDialogH;
            var dialog = AddPanel(c, shade, (WinW - dw) / 2f, (WinH - dh) / 2f, dw, dh, ColWindow);

            // The skin browser's second step replaces the item grid entirely.
            if (picker.SkinItem != null)
            {
                DrawSkinPicker(c, dialog, state, dw, dh);
                return;
            }

            string title;
            switch (picker.Target)
            {
                case PickTarget.AddProduct:
                    title = "Choose an output product";
                    break;
                case PickTarget.ReplaceProduct:
                    title = "Replace output product";
                    break;
                case PickTarget.MapEntry:
                    title = "Choose an item to add";
                    break;
                case PickTarget.EntryItem:
                    title = "Choose the input item";
                    break;
                case PickTarget.EntrySkin:
                    title = "Choose an item to see its skins";
                    break;
                case PickTarget.ProductSkin:
                    title = "Choose an item to see its skins";
                    break;
                default:
                    title = "Choose an item to override";
                    break;
            }

            var header = AddPanel(c, dialog, 0, dh - 48, dw, 48, ColBar);
            AddText(c, header, title, 14, 0, 500, 48, 14, ColText);
            AddButton(c, header, "X", "recyclemanagerui pkcancel", dw - 40, 12, 28, 24, ColRed, ColText, 12);

            var skinBrowse = picker.IsSkinBrowse;
            var results = SearchCatalog(picker.Search, !skinBrowse && picker.RecyclableOnly,
                skinBrowse && picker.SkinnableOnly);
            var pages = Mathf.Max(1, Mathf.CeilToInt(results.Count / (float)PickPageSize));
            picker.Page = Mathf.Clamp(picker.Page, 0, pages - 1);

            var searchY = dh - 86;
            AddText(c, dialog, "Search", 12, searchY, 54, 28, 11, ColTextDim);
            AddInput(c, dialog, picker.Search, "recyclemanagerui pksearch", 68, searchY, 400, 28, 12, 48);
            AddButton(c, dialog, "Clear", "recyclemanagerui pksearch", 474, searchY, 60, 28, ColNeutral, ColText, 11);

            if (skinBrowse)
            {
                AddButton(c, dialog, picker.SkinnableOnly ? "Skinnable only: ON" : "Skinnable only: OFF",
                    "recyclemanagerui pkonlyskin", 542, searchY, 168, 28,
                    picker.SkinnableOnly ? ColAccent : ColCard, ColText, 11);
            }
            else
            {
                AddButton(c, dialog, picker.RecyclableOnly ? "Recyclable only: ON" : "Recyclable only: OFF",
                    "recyclemanagerui pkonlyrec", 542, searchY, 168, 28,
                    picker.RecyclableOnly ? ColAccent : ColCard, ColText, 11);
            }

            AddText(c, dialog, $"{results.Count} match{(results.Count == 1 ? "" : "es")}",
                720, searchY, 188, 28, 11, ColTextDim, TextAnchor.MiddleRight);

            var gridTop = dh - 92;
            var startX = 13f;

            for (var i = 0; i < PickPageSize; i++)
            {
                var index = picker.Page * PickPageSize + i;
                if (index >= results.Count)
                    break;

                var definition = results[index];
                var col = i % PickCols;
                var line = i / PickCols;
                var cx = startX + col * (PickW + 6f);
                var cy = gridTop - (line + 1) * PickH - line * 6f;

                var card = AddCard(c, dialog, $"recyclemanagerui pkpick {definition.shortname}", cx, cy, PickW, PickH, ColCard);
                AddItemIcon(c, card, definition, 0, (PickW - 44) / 2f, PickH - 50, 44, 44);

                var label = DisplayNameOf(definition);
                if (label.Length > 30)
                {
                    label = label.Substring(0, 29) + "…";
                }

                if (skinBrowse)
                {
                    var count = SkinsForItem(definition.shortname).Count;
                    AddText(c, card, label, 2, 14, PickW - 4, 22, 8, ColText, TextAnchor.MiddleCenter);
                    AddText(c, card, $"{count} skin{(count == 1 ? "" : "s")}", 2, 2, PickW - 4, 14, 8,
                        count > 0 ? ColAccent : ColTextDim, TextAnchor.MiddleCenter);
                    continue;
                }

                AddText(c, card, label, 2, 4, PickW - 4, 30, 8, ColText, TextAnchor.MiddleCenter);

                if (definition.Blueprint == null)
                {
                    AddPanel(c, card, 0, 0, PickW, 3, ColRed);
                }
            }

            AddButton(c, dialog, "<", $"recyclemanagerui pkpage {picker.Page - 1}", 12, 10, 34, 24, ColNeutral, ColText, 12);
            AddText(c, dialog, $"page {picker.Page + 1} / {pages}", 52, 10, 140, 24, 11, ColTextDim);
            AddText(c, dialog, skinBrowse
                    ? "Only approved skins are listed. Any other ID can still be typed into the field by hand."
                    : "A red underline means the item has no blueprint, so vanilla returns nothing.",
                200, 10, 560, 24, 10, ColTextDim);
            AddButton(c, dialog, ">", $"recyclemanagerui pkpage {picker.Page + 1}", dw - 46, 10, 34, 24, ColNeutral, ColText, 12);
        }

        /// <summary>
        /// Step two of the skin browser: every skin the chosen item can wear. The tiles need no
        /// downloaded artwork - CuiImageComponent renders the item with the skin applied client
        /// side - which is what makes a 40-tile page affordable.
        /// </summary>
        private void DrawSkinPicker(CuiElementContainer c, string dialog, UiState state, float dw, float dh)
        {
            var picker = state.Picker;
            var current = CurrentSkinId(state);
            var definition = FindDefinition(picker.SkinItem);
            var itemName = definition != null ? DisplayNameOf(definition) : picker.SkinItem;

            var header = AddPanel(c, dialog, 0, dh - 48, dw, 48, ColBar);
            AddButton(c, header, "< Items", "recyclemanagerui pkskinback", 12, 12, 78, 24, ColNeutral, ColText, 11);
            AddItemIcon(c, header, definition, 0, 98, 6, 36, 36);
            AddText(c, header, $"Skins for {itemName}", 142, 0, 500, 48, 14, ColText);
            AddButton(c, header, "X", "recyclemanagerui pkcancel", dw - 40, 12, 28, 24, ColRed, ColText, 12);

            var all = SkinsForItem(picker.SkinItem);
            var results = all;

            if (!string.IsNullOrWhiteSpace(picker.SkinSearch))
            {
                var q = picker.SkinSearch.Trim();
                results = all.Where(choice =>
                        choice.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                        || choice.SkinId.ToString(CultureInfo.InvariantCulture).IndexOf(q, StringComparison.Ordinal) >= 0)
                    .ToList();
            }

            var pages = Mathf.Max(1, Mathf.CeilToInt(results.Count / (float)PickPageSize));
            picker.SkinPage = Mathf.Clamp(picker.SkinPage, 0, pages - 1);

            var searchY = dh - 86;
            AddText(c, dialog, "Search", 12, searchY, 54, 28, 11, ColTextDim);
            AddInput(c, dialog, picker.SkinSearch, "recyclemanagerui pkskinsearch", 68, searchY, 400, 28, 12, 48);
            AddButton(c, dialog, "Clear", "recyclemanagerui pkskinsearch", 474, searchY, 60, 28, ColNeutral, ColText, 11);

            AddText(c, dialog, results.Count == all.Count
                    ? $"{all.Count} skin{(all.Count == 1 ? "" : "s")}"
                    : $"{results.Count} of {all.Count} skins",
                542, searchY, 366, 28, 11, ColTextDim, TextAnchor.MiddleRight);

            if (all.Count == 0)
            {
                AddText(c, dialog, "This server's skin tables list no skins for this item.",
                    12, dh / 2f - 20, dw - 24, 40, 13, ColTextDim, TextAnchor.MiddleCenter);
            }

            var gridTop = dh - 92;
            var startX = 13f;

            for (var i = 0; i < PickPageSize; i++)
            {
                var index = picker.SkinPage * PickPageSize + i;
                if (index >= results.Count)
                    break;

                var choice = results[index];
                var col = i % PickCols;
                var line = i / PickCols;
                var cx = startX + col * (PickW + 6f);
                var cy = gridTop - (line + 1) * PickH - line * 6f;

                var selected = current != 0 && current == choice.SkinId;
                var card = AddCard(c, dialog, $"recyclemanagerui pkskin {choice.SkinId}", cx, cy, PickW, PickH,
                    selected ? ColAccentDim : ColCard);

                AddSkinTile(c, card, definition, choice.SkinId, (PickW - 44) / 2f, PickH - 50, 44, 44);
                AddText(c, card, Ellipsize(choice.Name, 34), 2, 4, PickW - 4, 30, 8, ColText, TextAnchor.MiddleCenter);

                if (selected)
                {
                    AddPanel(c, card, 0, 0, PickW, 3, ColAccent);
                }
            }

            AddButton(c, dialog, "<", $"recyclemanagerui pkskinpage {picker.SkinPage - 1}", 12, 10, 34, 24,
                ColNeutral, ColText, 12);
            AddText(c, dialog, $"page {picker.SkinPage + 1} / {pages}", 52, 10, 140, 24, 11, ColTextDim);
            AddText(c, dialog, "Search matches a skin's name or its ID.", 200, 10, 560, 24, 10, ColTextDim);
            AddButton(c, dialog, ">", $"recyclemanagerui pkskinpage {picker.SkinPage + 1}", dw - 46, 10, 34, 24,
                ColNeutral, ColText, 12);
        }

        /// <summary>The skin id the field already holds, so the current choice reads as selected.</summary>
        private static ulong CurrentSkinId(UiState state)
        {
            var picker = state.Picker;
            if (picker == null || state.Edit == null)
                return 0UL;

            if (picker.Target == PickTarget.EntrySkin)
                return state.Edit.SkinId;

            if (picker.Target == PickTarget.ProductSkin
                && picker.ProductIndex >= 0 && picker.ProductIndex < state.Edit.Products.Count)
            {
                return state.Edit.Products[picker.ProductIndex].SkinId;
            }

            return 0UL;
        }

        /// <summary>
        /// One skin tile. The client renders the item wearing the skin, so a full page of these
        /// costs nothing to serve; only a skin whose item is unknown falls back to the resolver.
        /// </summary>
        private void AddSkinTile(CuiElementContainer c, string parent, ItemDefinition definition, ulong skinId,
            float x, float y, float w, float h)
        {
            if (definition == null)
            {
                AddSkinIcon(c, parent, skinId, x, y, w, h);
                return;
            }

            AddItemIcon(c, parent, definition, skinId, x, y, w, h);
        }

        #endregion
    }
}
