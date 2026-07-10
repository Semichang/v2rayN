namespace ServiceLib.ViewModels;

public class ProfilesViewModel : MyReactiveObject
{
    #region private prop

    private List<ProfileItem> _lstProfile;
    private string _serverFilter = string.Empty;
    private readonly Dictionary<string, bool> _dicHeaderSort = new();
    private SpeedtestService? _speedtestService;
    private string? _pendingSelectIndexId;
    private readonly HashSet<string> _autoSelectUnavailableIds = [];
    private CancellationTokenSource? _autoSelectMonitorCts;
    private DateTime _autoSelectLastFullTestUtc = DateTime.MinValue;
    private bool _autoSelectSubscriptionUpdateInProgress;

    #endregion private prop

    #region ObservableCollection

    public IObservableCollection<ProfileItemModel> ProfileItems { get; } = new ObservableCollectionExtended<ProfileItemModel>();

    public IObservableCollection<SubItem> SubItems { get; } = new ObservableCollectionExtended<SubItem>();

    [Reactive]
    public ProfileItemModel SelectedProfile { get; set; }

    public IList<ProfileItemModel> SelectedProfiles { get; set; }

    [Reactive]
    public SubItem SelectedSub { get; set; }

    [Reactive]
    public SubItem SelectedMoveToGroup { get; set; }

    [Reactive]
    public string ServerFilter { get; set; }

    [Reactive]
    public string AutoSelectButtonText { get; set; } = "AUTO";

    [Reactive]
    public string AutoSelectToolTip { get; set; } = "Smart auto-select is idle";

    [Reactive]
    public bool IsAutoSelectRunning { get; set; }

    [Reactive]
    public bool IsAutoSelectEnabled { get; set; }

    #endregion ObservableCollection

    #region Menu

    //servers delete
    public ReactiveCommand<Unit, Unit> EditServerCmd { get; }

    public ReactiveCommand<Unit, Unit> RemoveServerCmd { get; }
    public ReactiveCommand<Unit, Unit> RemoveDuplicateServerCmd { get; }
    public ReactiveCommand<Unit, Unit> CopyServerCmd { get; }
    public ReactiveCommand<Unit, Unit> SetDefaultServerCmd { get; }
    public ReactiveCommand<Unit, Unit> ShareServerCmd { get; }
    public ReactiveCommand<Unit, Unit> GenGroupAllServerCmd { get; }
    public ReactiveCommand<Unit, Unit> GenGroupRegionServerCmd { get; }

    //servers move
    public ReactiveCommand<Unit, Unit> MoveTopCmd { get; }

    public ReactiveCommand<Unit, Unit> MoveUpCmd { get; }
    public ReactiveCommand<Unit, Unit> MoveDownCmd { get; }
    public ReactiveCommand<Unit, Unit> MoveBottomCmd { get; }
    public ReactiveCommand<SubItem, Unit> MoveToGroupCmd { get; }

    //servers ping
    public ReactiveCommand<Unit, Unit> MixedTestServerCmd { get; }
    public ReactiveCommand<Unit, Unit> AutoSelectServerCmd { get; }

    public ReactiveCommand<Unit, Unit> TcpingServerCmd { get; }
    public ReactiveCommand<Unit, Unit> RealPingServerCmd { get; }
    public ReactiveCommand<Unit, Unit> UdpTestServerCmd { get; }
    public ReactiveCommand<Unit, Unit> SpeedServerCmd { get; }
    public ReactiveCommand<Unit, Unit> SortServerResultCmd { get; }
    public ReactiveCommand<Unit, Unit> RemoveInvalidServerResultCmd { get; }
    public ReactiveCommand<Unit, Unit> FastRealPingCmd { get; }

    //servers export
    public ReactiveCommand<Unit, Unit> Export2ClientConfigCmd { get; }

    public ReactiveCommand<Unit, Unit> Export2ClientConfigClipboardCmd { get; }
    public ReactiveCommand<Unit, Unit> Export2ShareUrlCmd { get; }
    public ReactiveCommand<Unit, Unit> Export2ShareUrlBase64Cmd { get; }
    public ReactiveCommand<Unit, Unit> Export2InnerUriCmd { get; }

    public ReactiveCommand<Unit, Unit> AddSubCmd { get; }
    public ReactiveCommand<Unit, Unit> EditSubCmd { get; }
    public ReactiveCommand<Unit, Unit> DeleteSubCmd { get; }

    #endregion Menu

    #region Init

    public ProfilesViewModel(Func<EViewAction, object?, Task<bool>>? updateView)
    {
        _config = AppManager.Instance.Config;
        _updateView = updateView;

        #region WhenAnyValue && ReactiveCommand

        var canEditRemove = this.WhenAnyValue(
           x => x.SelectedProfile,
           selectedSource => selectedSource != null && !selectedSource.IndexId.IsNullOrEmpty());
        var canAutoSelect = this.WhenAnyValue(
            x => x.IsAutoSelectRunning,
            running => !running);

        this.WhenAnyValue(
            x => x.SelectedSub,
            y => y != null && !y.Remarks.IsNullOrEmpty() && _config.SubIndexId != y.Id)
                .Subscribe(async c => await SubSelectedChangedAsync(c));
        this.WhenAnyValue(
             x => x.SelectedMoveToGroup,
             y => y != null && !y.Remarks.IsNullOrEmpty())
                 .Subscribe(async c => await MoveToGroup(c));

        this.WhenAnyValue(
          x => x.ServerFilter,
          y => y != null && _serverFilter != y)
              .Subscribe(async c => await ServerFilterChanged(c));

        //servers delete
        EditServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await EditServerAsync();
        }, canEditRemove);
        RemoveServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await RemoveServerAsync();
        }, canEditRemove);
        RemoveDuplicateServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await RemoveDuplicateServer();
        });
        CopyServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await CopyServer();
        }, canEditRemove);
        SetDefaultServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SetDefaultServer();
        }, canEditRemove);
        ShareServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ShareServerAsync();
        }, canEditRemove);
        GenGroupAllServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await GenGroupAllServer();
        }, canEditRemove);
        GenGroupRegionServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await GenGroupRegionServer();
        }, canEditRemove);

        //servers move
        MoveTopCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveServer(EMove.Top);
        }, canEditRemove);
        MoveUpCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveServer(EMove.Up);
        }, canEditRemove);
        MoveDownCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveServer(EMove.Down);
        }, canEditRemove);
        MoveBottomCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveServer(EMove.Bottom);
        }, canEditRemove);
        MoveToGroupCmd = ReactiveCommand.CreateFromTask<SubItem>(async sub =>
        {
            SelectedMoveToGroup = sub;
        });

        //servers ping
        FastRealPingCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.FastRealping);
        });
        MixedTestServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.Mixedtest);
        });
        AutoSelectServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ToggleAutoSelectMode();
        });
        TcpingServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.Tcping);
        }, canEditRemove);
        RealPingServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.Realping);
        }, canEditRemove);
        UdpTestServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.UdpTest);
        }, canEditRemove);
        SpeedServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.Speedtest);
        }, canEditRemove);
        SortServerResultCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SortServer(nameof(EServerColName.DelayVal));
        });
        RemoveInvalidServerResultCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await RemoveInvalidServerResult();
        });
        //servers export
        Export2ClientConfigCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await Export2ClientConfigAsync(false);
        }, canEditRemove);
        Export2ClientConfigClipboardCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await Export2ClientConfigAsync(true);
        }, canEditRemove);
        Export2ShareUrlCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await Export2ShareUrlAsync(false);
        }, canEditRemove);
        Export2ShareUrlBase64Cmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await Export2ShareUrlAsync(true);
        }, canEditRemove);
        Export2InnerUriCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await Export2InnerUrlAsync();
        }, canEditRemove);

        //Subscription
        AddSubCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await EditSubAsync(true);
        });
        EditSubCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await EditSubAsync(false);
        });
        DeleteSubCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await DeleteSubAsync();
        });

        #endregion WhenAnyValue && ReactiveCommand

        #region AppEvents

        AppEvents.ProfilesRefreshRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(async _ => await RefreshServersBiz());

        AppEvents.SubscriptionsRefreshRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(async _ => await RefreshSubscriptions());

        AppEvents.SubscriptionUpdateStarted
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ => HandleAutoSelectSubscriptionUpdateStarted());

        AppEvents.SubscriptionUpdateCompleted
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(async success => await HandleAutoSelectSubscriptionUpdateCompleted(success));

        AppEvents.DispatcherStatisticsRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(async result => await UpdateStatistics(result));

        AppEvents.SetDefaultServerRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(async indexId => await SetDefaultServer(indexId));

        #endregion AppEvents

        _ = Init();
    }

    private async Task Init()
    {
        SelectedProfile = new();
        SelectedSub = new();
        SelectedMoveToGroup = new();

        _autoSelectUnavailableIds.Clear();
        foreach (var id in _config.SpeedTestItem.AutoSelectQuarantinedIds ?? [])
        {
            if (id.IsNotEmpty())
            {
                _autoSelectUnavailableIds.Add(id);
            }
        }

        await RefreshSubscriptions();
        IsAutoSelectEnabled = _config.SpeedTestItem.AutoSelectEnabled;
        if (IsAutoSelectEnabled)
        {
            StartAutoSelectMonitor();
        }
        else
        {
            await RestoreManualServer();
        }
        SetAutoSelectState("IDLE");
        //await RefreshServers();
    }

    #endregion Init

    #region Actions

    private void Reload()
    {
        AppEvents.ReloadRequested.Publish();
    }

    public async Task SetSpeedTestResult(SpeedTestResult result)
    {
        if (result.IndexId.IsNullOrEmpty())
        {
            NoticeManager.Instance.SendMessageEx(result.Delay);
            NoticeManager.Instance.Enqueue(result.Delay);
            return;
        }
        var item = ProfileItems.FirstOrDefault(it => it.IndexId == result.IndexId);
        if (item == null)
        {
            return;
        }

        if (result.Delay.IsNotEmpty())
        {
            item.Delay = result.Delay.ToInt();
            item.DelayVal = result.Delay ?? string.Empty;
        }
        if (result.Speed.IsNotEmpty())
        {
            item.SpeedVal = result.Speed ?? string.Empty;
        }
        if (result.IpInfo.IsNotEmpty())
        {
            item.IpInfo = result.IpInfo ?? string.Empty;
        }
        await Task.CompletedTask;
    }

    public async Task UpdateStatistics(ServerSpeedItem update)
    {
        if (!_config.GuiItem.EnableStatistics
            || (update.ProxyUp + update.ProxyDown) <= 0
            || DateTime.Now.Second % 3 != 0)
        {
            return;
        }

        try
        {
            var item = ProfileItems.FirstOrDefault(it => it.IndexId == update.IndexId);
            if (item != null)
            {
                item.TodayDown = Utils.HumanFy(update.TodayDown);
                item.TodayUp = Utils.HumanFy(update.TodayUp);
                item.TotalDown = Utils.HumanFy(update.TotalDown);
                item.TotalUp = Utils.HumanFy(update.TotalUp);
            }
        }
        catch
        {
        }
        await Task.CompletedTask;
    }

    #endregion Actions

    #region Servers && Groups

    private async Task SubSelectedChangedAsync(bool c)
    {
        if (!c)
        {
            return;
        }
        _config.SubIndexId = SelectedSub?.Id;

        await RefreshServers();

        await _updateView?.Invoke(EViewAction.ProfilesFocus, null);
    }

    private async Task ServerFilterChanged(bool c)
    {
        if (!c)
        {
            return;
        }
        _serverFilter = ServerFilter;
        if (_serverFilter.IsNullOrEmpty())
        {
            await RefreshServers();
        }
    }

    public async Task RefreshServers()
    {
        AppEvents.ProfilesRefreshRequested.Publish();

        await Task.Delay(200);
    }

    private async Task RefreshServersBiz()
    {
        var lstModel = await GetProfileItemsEx(_config.SubIndexId, _serverFilter);
        var autoGroupRemarks = _config.SpeedTestItem.AutoSelectGroupRemarks;
        lstModel = lstModel
            .Where(item => !(item.ConfigType == EConfigType.PolicyGroup
                && (item.Remarks == autoGroupRemarks || item.Remarks == "[AUTO] Speed + ping reserve")))
            .ToList();
        if (IsAutoSelectEnabled
            && _config.SpeedTestItem.AutoSelectHideUnavailable
            && _autoSelectUnavailableIds.Count > 0)
        {
            lstModel = lstModel
                .Where(item => item.ConfigType.IsComplexType() || !_autoSelectUnavailableIds.Contains(item.IndexId))
                .ToList();
        }
        _lstProfile = JsonUtils.Deserialize<List<ProfileItem>>(JsonUtils.Serialize(lstModel)) ?? [];

        ProfileItems.Clear();
        ProfileItems.AddRange(lstModel);
        if (lstModel.Count > 0)
        {
            ProfileItemModel? selected = null;
            if (!_pendingSelectIndexId.IsNullOrEmpty())
            {
                selected = lstModel.FirstOrDefault(t => t.IndexId == _pendingSelectIndexId);
                _pendingSelectIndexId = null;
            }
            selected ??= lstModel.FirstOrDefault(t => t.IndexId == _config.IndexId);
            SelectedProfile = selected ?? lstModel.First();
        }

        await _updateView?.Invoke(EViewAction.DispatcherRefreshServersBiz, null);
    }

    private async Task RefreshSubscriptions()
    {
        var subItems = await AppManager.Instance.SubItems();
        subItems.Insert(0, new SubItem { Remarks = ResUI.AllGroupServers });

        SubItems.Clear();
        SubItems.AddRange(subItems);

        SelectedSub = (_config.SubIndexId.IsNotEmpty()
                        ? subItems.FirstOrDefault(t => t.Id == _config.SubIndexId)
                        : null) ?? subItems.FirstOrDefault();
    }

    private async Task<List<ProfileItemModel>?> GetProfileItemsEx(string subid, string filter)
    {
        var lstModel = await AppManager.Instance.ProfileModels(_config.SubIndexId, filter);

        await ConfigHandler.SetDefaultServer(_config, lstModel);

        var lstServerStat = (_config.GuiItem.EnableStatistics ? StatisticsManager.Instance.ServerStat : null) ?? [];
        var lstProfileExs = await ProfileExManager.Instance.GetProfileExs();
        lstModel = (from t in lstModel
                    join t2 in lstServerStat on t.IndexId equals t2.IndexId into t2b
                    from t22 in t2b.DefaultIfEmpty()
                    join t3 in lstProfileExs on t.IndexId equals t3.IndexId into t3b
                    from t33 in t3b.DefaultIfEmpty()
                    select new ProfileItemModel
                    {
                        IndexId = t.IndexId,
                        ConfigType = t.ConfigType,
                        Remarks = t.Remarks,
                        Address = t.Address,
                        Port = t.Port,
                        //Security = t.Security,
                        Network = t.Network,
                        StreamSecurity = t.StreamSecurity,
                        Subid = t.Subid,
                        SubRemarks = t.SubRemarks,
                        IsActive = t.IndexId == _config.IndexId,
                        Sort = t33?.Sort ?? 0,
                        Delay = t33?.Delay ?? 0,
                        Speed = t33?.Speed ?? 0,
                        DelayVal = t33?.Delay != 0 ? $"{t33?.Delay}" : string.Empty,
                        SpeedVal = t33?.Speed > 0 ? $"{t33?.Speed}" : t33?.Message ?? string.Empty,
                        IpInfo = t33?.IpInfo ?? string.Empty,
                        TodayDown = t22 == null ? "" : Utils.HumanFy(t22.TodayDown),
                        TodayUp = t22 == null ? "" : Utils.HumanFy(t22.TodayUp),
                        TotalDown = t22 == null ? "" : Utils.HumanFy(t22.TotalDown),
                        TotalUp = t22 == null ? "" : Utils.HumanFy(t22.TotalUp)
                    }).OrderBy(t => t.Sort).ToList();

        return lstModel;
    }

    #endregion Servers && Groups

    #region Add Servers

    private async Task<List<ProfileItem>?> GetProfileItems(bool latest)
    {
        var lstSelected = new List<ProfileItem>();
        if (SelectedProfiles == null || SelectedProfiles.Count <= 0)
        {
            return null;
        }

        var orderProfiles = SelectedProfiles?.OrderBy(t => t.Sort);
        if (latest)
        {
            lstSelected.AddRange(await AppManager.Instance.GetProfileItemsOrderedByIndexIds(orderProfiles.Select(sp => sp?.IndexId)));
        }
        else
        {
            lstSelected = JsonUtils.Deserialize<List<ProfileItem>>(JsonUtils.Serialize(orderProfiles));
        }

        return lstSelected;
    }

    public async Task EditServerAsync()
    {
        if (string.IsNullOrEmpty(SelectedProfile?.IndexId))
        {
            return;
        }
        var item = await AppManager.Instance.GetProfileItem(SelectedProfile.IndexId);
        if (item is null)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectServer);
            return;
        }
        var eConfigType = item.ConfigType;

        bool? ret = false;
        if (eConfigType == EConfigType.Custom)
        {
            ret = await _updateView?.Invoke(EViewAction.AddServer2Window, item);
        }
        else if (eConfigType.IsGroupType())
        {
            ret = await _updateView?.Invoke(EViewAction.AddGroupServerWindow, item);
        }
        else
        {
            ret = await _updateView?.Invoke(EViewAction.AddServerWindow, item);
        }
        if (ret == true)
        {
            await RefreshServers();
            if (item.IndexId == _config.IndexId)
            {
                Reload();
            }
        }
    }

    public async Task RemoveServerAsync()
    {
        var lstSelected = await GetProfileItems(true);
        if (lstSelected == null)
        {
            return;
        }
        if (await _updateView?.Invoke(EViewAction.ShowYesNo, null) == false)
        {
            return;
        }
        var exists = lstSelected.Exists(t => t.IndexId == _config.IndexId);

        await ConfigHandler.RemoveServers(_config, lstSelected);
        NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
        if (lstSelected.Count == ProfileItems.Count)
        {
            ProfileItems.Clear();
        }
        await RefreshServers();
        if (exists)
        {
            Reload();
        }
    }

    private async Task RemoveDuplicateServer()
    {
        if (await _updateView?.Invoke(EViewAction.ShowYesNo, null) == false)
        {
            return;
        }

        var tuple = await ConfigHandler.DedupServerList(_config, _config.SubIndexId);
        if (tuple.Item1 > 0 || tuple.Item2 > 0)
        {
            await RefreshServers();
            Reload();
        }
        NoticeManager.Instance.Enqueue(string.Format(ResUI.RemoveDuplicateServerResult, tuple.Item1, tuple.Item2));
    }

    private async Task CopyServer()
    {
        var lstSelected = await GetProfileItems(false);
        if (lstSelected == null)
        {
            return;
        }
        if (await ConfigHandler.CopyServer(_config, lstSelected) == 0)
        {
            await RefreshServers();
            NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
        }
    }

    public async Task SetDefaultServer()
    {
        if (string.IsNullOrEmpty(SelectedProfile?.IndexId))
        {
            return;
        }
        await SetDefaultServer(SelectedProfile.IndexId);
    }

    private async Task SetDefaultServer(string? indexId)
    {
        if (indexId.IsNullOrEmpty())
        {
            return;
        }
        if (indexId == _config.IndexId)
        {
            return;
        }
        if (IsAutoSelectEnabled)
        {
            await EnterManualModeForSelection(indexId);
        }
        var item = await AppManager.Instance.GetProfileItem(indexId);
        if (item is null)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectServer);
            return;
        }

        if (await ConfigHandler.SetDefaultServerIndex(_config, indexId) == 0)
        {
            await RefreshServers();
            Reload();
        }
    }

    public async Task ShareServerAsync()
    {
        var item = await AppManager.Instance.GetProfileItem(SelectedProfile.IndexId);
        if (item is null)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectServer);
            return;
        }
        var url = FmtHandler.GetShareUri(item);
        if (url.IsNullOrEmpty())
        {
            return;
        }

        await _updateView?.Invoke(EViewAction.ShareServer, url);
    }

    private async Task GenGroupAllServer()
    {
        var ret = await ConfigHandler.AddGroupAllServer(_config, SelectedSub);
        if (ret.Success != true)
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }
        _pendingSelectIndexId = ret.Data?.ToString();
        await RefreshServers();
    }

    private async Task GenGroupRegionServer()
    {
        var ret = await ConfigHandler.AddGroupRegionServer(_config, SelectedSub);
        if (ret.Success != true)
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }
        var indexIdList = ret.Data as List<string>;
        _pendingSelectIndexId = indexIdList?.FirstOrDefault();
        await RefreshServers();
    }

    public async Task SortServer(string colName)
    {
        if (colName.IsNullOrEmpty())
        {
            return;
        }

        _dicHeaderSort.TryAdd(colName, true);
        _dicHeaderSort.TryGetValue(colName, out var asc);
        if (await ConfigHandler.SortServers(_config, _config.SubIndexId, colName, asc) != 0)
        {
            return;
        }
        _dicHeaderSort[colName] = !asc;
        await RefreshServers();
    }

    public async Task RemoveInvalidServerResult()
    {
        var count = await ConfigHandler.RemoveInvalidServerResult(_config, _config.SubIndexId);
        await RefreshServers();
        NoticeManager.Instance.Enqueue(string.Format(ResUI.RemoveInvalidServerResultTip, count));
    }

    //move server
    private async Task MoveToGroup(bool c)
    {
        if (!c)
        {
            return;
        }

        var lstSelected = await GetProfileItems(true);
        if (lstSelected == null)
        {
            return;
        }

        await ConfigHandler.MoveToGroup(_config, lstSelected, SelectedMoveToGroup.Id);
        NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);

        await RefreshServers();
        SelectedMoveToGroup = null;
        SelectedMoveToGroup = new();
    }

    public async Task MoveServer(EMove eMove)
    {
        var item = _lstProfile.FirstOrDefault(t => t.IndexId == SelectedProfile.IndexId);
        if (item is null)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectServer);
            return;
        }

        var index = _lstProfile.IndexOf(item);
        if (index < 0)
        {
            return;
        }
        if (await ConfigHandler.MoveServer(_config, _lstProfile, index, eMove) == 0)
        {
            await RefreshServers();
        }
    }

    public async Task MoveServerTo(int startIndex, ProfileItemModel targetItem)
    {
        var targetIndex = ProfileItems.IndexOf(targetItem);
        if (startIndex >= 0 && targetIndex >= 0 && startIndex != targetIndex)
        {
            if (await ConfigHandler.MoveServer(_config, _lstProfile, startIndex, EMove.Position, targetIndex) == 0)
            {
                await RefreshServers();
            }
        }
    }

    public async Task ServerSpeedtest(ESpeedActionType actionType)
    {
        List<ProfileItem>? lstSelected;
        if (actionType is ESpeedActionType.Mixedtest or ESpeedActionType.FastRealping)
        {
            if (actionType == ESpeedActionType.FastRealping)
            {
                actionType = ESpeedActionType.Realping;
            }

            lstSelected = JsonUtils.Deserialize<List<ProfileItem>>(JsonUtils.Serialize(ProfileItems?.OrderBy(t => t.Sort)));
        }
        else
        {
            lstSelected = await GetProfileItems(false);
        }

        if (lstSelected is null || lstSelected.Count <= 0)
        {
            return;
        }

        _speedtestService ??= new SpeedtestService(_config, async (SpeedTestResult result) =>
        {
            RxSchedulers.MainThreadScheduler.Schedule(result, (scheduler, result) =>
            {
                _ = SetSpeedTestResult(result);
                return Disposable.Empty;
            });
            await Task.CompletedTask;
        });
        _speedtestService?.RunLoop(actionType, lstSelected);
    }

    public async Task ToggleAutoSelectMode()
    {
        if (IsAutoSelectEnabled)
        {
            await DisableAutoSelectMode();
        }
        else
        {
            await EnableAutoSelectMode();
        }
    }

    private bool IsInternalAutoGroup(ProfileItem? item)
    {
        return item is not null
            && item.ConfigType == EConfigType.PolicyGroup
            && item.IsSub == false
            && (item.Remarks == _config.SpeedTestItem.AutoSelectGroupRemarks
                || item.Remarks == "[AUTO] Speed + ping reserve");
    }

    private async Task EnableAutoSelectMode()
    {
        if (IsAutoSelectRunning)
        {
            return;
        }

        var current = await AppManager.Instance.GetProfileItem(_config.IndexId);
        if (current is not null && !current.ConfigType.IsComplexType())
        {
            _config.SpeedTestItem.AutoSelectPreviousManualIndexId = current.IndexId;
        }

        _config.SpeedTestItem.AutoSelectEnabled = true;
        _config.SpeedTestItem.AutoSelectMonitorEnabled = true;
        IsAutoSelectEnabled = true;
        await ConfigHandler.SaveConfig(_config);

        StartAutoSelectMonitor();
        SetAutoSelectState("IDLE");
        NoticeManager.Instance.Enqueue("Автоподбор включён");
        await AutoSelectServers();
    }

    private async Task DisableAutoSelectMode(bool restoreManualServer = true)
    {
        _speedtestService?.ExitLoop();
        StopAutoSelectMonitor();

        _config.SpeedTestItem.AutoSelectEnabled = false;
        IsAutoSelectEnabled = false;
        IsAutoSelectRunning = false;

        if (restoreManualServer)
        {
            await RestoreManualServer();
        }

        await ConfigHandler.SaveConfig(_config);
        await RefreshServers();
        Reload();
        SetAutoSelectState("IDLE");
        NoticeManager.Instance.Enqueue("Автоподбор выключен — ручной режим");
    }

    private async Task RestoreManualServer()
    {
        var restoreId = _config.SpeedTestItem.AutoSelectPreviousManualIndexId;
        var restoreItem = restoreId.IsNotEmpty()
            ? await AppManager.Instance.GetProfileItem(restoreId)
            : null;

        if (restoreItem is null || restoreItem.ConfigType.IsComplexType())
        {
            var current = await AppManager.Instance.GetProfileItem(_config.IndexId);
            if (IsInternalAutoGroup(current))
            {
                var childIds = Utils.String2List(current!.GetProtocolExtra().ChildItems) ?? [];
                restoreItem = (await AppManager.Instance.GetProfileItemsOrderedByIndexIds(childIds))
                    .FirstOrDefault(item => !item.ConfigType.IsComplexType());
            }
        }

        if (restoreItem is not null && !restoreItem.ConfigType.IsComplexType())
        {
            _config.SpeedTestItem.AutoSelectPreviousManualIndexId = restoreItem.IndexId;
            await ConfigHandler.SetDefaultServerIndex(_config, restoreItem.IndexId);
        }
    }

    private async Task EnterManualModeForSelection(string indexId)
    {
        _speedtestService?.ExitLoop();
        StopAutoSelectMonitor();
        _config.SpeedTestItem.AutoSelectEnabled = false;
        _config.SpeedTestItem.AutoSelectPreviousManualIndexId = indexId;
        IsAutoSelectEnabled = false;
        IsAutoSelectRunning = false;
        await ConfigHandler.SaveConfig(_config);
        SetAutoSelectState("IDLE");
    }

    public async Task ApplyAutoSelectSettings()
    {
        StopAutoSelectMonitor();
        SetAutoSelectState("IDLE");

        if (IsAutoSelectEnabled)
        {
            StartAutoSelectMonitor();
            if (!IsAutoSelectRunning)
            {
                await AutoSelectServers(true);
            }
        }
        else
        {
            await RefreshServers();
        }
    }

    private bool IsExcludedFromAutoSelect(ProfileItem item)
    {
        var pattern = _config.SpeedTestItem.AutoSelectExcludeRegex;
        if (pattern.IsNullOrEmpty())
        {
            return false;
        }

        var searchable = $"{item.Remarks} {item.Address}";
        try
        {
            return System.Text.RegularExpressions.Regex.IsMatch(
                searchable,
                pattern,
                System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(250));
        }
        catch
        {
            // An invalid user expression must not disable all servers.
            return false;
        }
    }

    public async Task AutoSelectServers(bool automatic = false)
    {
        if (!IsAutoSelectEnabled
            || IsAutoSelectRunning
            || _autoSelectSubscriptionUpdateInProgress)
        {
            return;
        }

        IsAutoSelectRunning = true;
        SetAutoSelectState("DIRECT");

        try
        {
            var source = await AppManager.Instance.ProfileItems(_config.SubIndexId);
            var selected = source?
                .Where(item => !item.ConfigType.IsComplexType())
                .Where(item => !_autoSelectUnavailableIds.Contains(item.IndexId))
                .Where(item => !IsExcludedFromAutoSelect(item))
                .ToList() ?? [];

            if (selected.Count == 0)
            {
                var quarantineCount = _autoSelectUnavailableIds.Count;
                var message = quarantineCount > 0
                    ? $"Все доступные серверы исключены или находятся в карантине ({quarantineCount}). Карантин очистится после успешного обновления подписки."
                    : "В выбранной группе нет серверов для автоподбора.";
                await FinishAutoSelectState("НЕТ УЗЛОВ", message);
                return;
            }

            EnsureAutoSelectService();
            _speedtestService!.RunAutoSelectLoop(
                selected,
                async result =>
                {
                    RxSchedulers.MainThreadScheduler.Schedule(result, (scheduler, state) =>
                    {
                        _ = ApplyAutoSelectResult(state, automatic);
                        return Disposable.Empty;
                    });
                    await Task.CompletedTask;
                },
                async state =>
                {
                    RxSchedulers.MainThreadScheduler.Schedule(state, (scheduler, value) =>
                    {
                        SetAutoSelectState(value);
                        return Disposable.Empty;
                    });
                    await Task.CompletedTask;
                });
        }
        catch (Exception ex)
        {
            Logging.SaveLog("AutoSelect", ex);
            await FinishAutoSelectState("ОШИБКА", ex.Message);
        }
    }

    private void EnsureAutoSelectService()
    {
        _speedtestService ??= new SpeedtestService(_config, async (SpeedTestResult result) =>
        {
            RxSchedulers.MainThreadScheduler.Schedule(result, (scheduler, state) =>
            {
                _ = SetSpeedTestResult(state);
                return Disposable.Empty;
            });
            await Task.CompletedTask;
        });
    }

    private void SetAutoSelectState(string state)
    {
        switch (state)
        {
            case "DIRECT":
                AutoSelectButtonText = "NET…";
                AutoSelectToolTip = "Прямая проверка интернета без системного прокси и без VPN";
                break;
            case "PING":
                AutoSelectButtonText = "PING…";
                AutoSelectToolTip = "Проверка доступности всех серверов";
                break;
            case "SPEED":
                AutoSelectButtonText = "SPEED…";
                AutoSelectToolTip = "Тест скорости только через доступные серверы";
                break;
            case "CHECK":
                AutoSelectButtonText = "CHECK…";
                AutoSelectToolTip = "Фоновая проверка основного и резервных серверов";
                break;
            case "GROUP":
                AutoSelectButtonText = "GROUP…";
                AutoSelectToolTip = "Обновление внутренней автоматической группы";
                break;
            case "SUBSCRIPTION":
                AutoSelectButtonText = "ОБНОВЛЕНИЕ…";
                AutoSelectToolTip = "Автотест остановлен до завершения обновления подписки";
                break;
            default:
                AutoSelectButtonText = IsAutoSelectEnabled ? "AUTO: ВКЛ" : "AUTO: ВЫКЛ";
                AutoSelectToolTip = IsAutoSelectEnabled
                    ? "Автоматический режим включён. Нажмите, чтобы перейти в ручной режим."
                    : "Ручной режим v2rayN. Нажмите, чтобы включить автоподбор.";
                break;
        }
    }

    private async Task FinishAutoSelectState(string text, string tooltip)
    {
        AutoSelectButtonText = text;
        AutoSelectToolTip = tooltip;
        IsAutoSelectRunning = false;
        await Task.Delay(2_500);
        if (!IsAutoSelectRunning)
        {
            SetAutoSelectState("IDLE");
        }
    }

    private async Task ApplyAutoSelectResult(AutoSelectResult result, bool automatic)
    {
        if (!IsAutoSelectEnabled || _autoSelectSubscriptionUpdateInProgress)
        {
            IsAutoSelectRunning = false;
            SetAutoSelectState(_autoSelectSubscriptionUpdateInProgress ? "SUBSCRIPTION" : "IDLE");
            return;
        }

        foreach (var id in result.UnavailableIds)
        {
            if (id.IsNotEmpty())
            {
                _autoSelectUnavailableIds.Add(id);
            }
        }

        _config.SpeedTestItem.AutoSelectQuarantinedIds =
            _autoSelectUnavailableIds.OrderBy(id => id).ToList();

        if (result.TestedCount > 0)
        {
            _config.SpeedTestItem.AutoSelectScanCursor = Math.Max(0, result.NextScanCursor);
        }

        await ConfigHandler.SaveConfig(_config);

        if (!result.DirectInternetAvailable)
        {
            await RefreshServers();
            await FinishAutoSelectState(
                "OFFLINE",
                result.ErrorMessage.IsNotEmpty()
                    ? result.ErrorMessage
                    : "Нет прямого доступа в интернет; текущая группа не изменена");
            return;
        }

        if (result.Best is null || result.Ranked.Count == 0)
        {
            await RefreshServers();
            var details = result.ErrorMessage.IsNotEmpty()
                ? result.ErrorMessage
                : "В проверенной части списка не найден рабочий сервер";
            await FinishAutoSelectState(
                "НЕТ УЗЛОВ",
                $"{details} Проверено: {result.TestedCount}; в карантине: {_autoSelectUnavailableIds.Count}. Следующий цикл продолжит с другого места.");
            return;
        }

        // A subscription refresh can replace profile IDs. Resolve every child
        // again immediately before writing the internal PolicyGroup.
        var rankedIds = result.Ranked
            .Select(item => item.IndexId)
            .Where(id => id.IsNotEmpty())
            .Distinct()
            .ToList();

        var existingChildren = await AppManager.Instance.GetProfileItemsOrderedByIndexIds(rankedIds);
        var existingIds = existingChildren
            .Select(item => item.IndexId)
            .Where(id => id.IsNotEmpty())
            .ToHashSet();

        var validRanked = result.Ranked
            .Where(item => existingIds.Contains(item.IndexId)
                && !_autoSelectUnavailableIds.Contains(item.IndexId))
            .ToList();

        if (validRanked.Count == 0)
        {
            await RefreshServers();
            await FinishAutoSelectState(
                "СПИСОК ИЗМЕНЁН",
                "Серверы были заменены во время теста. Автогруппа не активирована; после обновления подписки будет выполнен новый цикл.");
            return;
        }

        SetAutoSelectState("GROUP");
        var groupRemarks = _config.SpeedTestItem.AutoSelectGroupRemarks;
        var profileItems = await AppManager.Instance.ProfileItems(_config.SubIndexId);
        var group = profileItems?.FirstOrDefault(IsInternalAutoGroup);

        group ??= new ProfileItem
        {
            IndexId = string.Empty,
            ConfigType = EConfigType.PolicyGroup,
            IsSub = false,
        };

        group.CoreType = validRanked[0].CoreType;
        group.ConfigType = EConfigType.PolicyGroup;
        group.Remarks = groupRemarks;
        group.Subid = _config.SubIndexId ?? string.Empty;
        group.IsSub = false;
        group.SetProtocolExtra(group.GetProtocolExtra() with
        {
            GroupType = EConfigType.PolicyGroup.ToString(),
            ChildItems = Utils.List2String(validRanked.Select(item => item.IndexId).ToList()),
            SubChildItems = null,
            Filter = null,
            MultipleLoad = EMultipleLoad.Fallback,
        });

        if (await ConfigHandler.AddServerCommon(_config, group, true) != 0)
        {
            await FinishAutoSelectState("ОШИБКА", "Не удалось обновить внутреннюю автоматическую группу");
            return;
        }

        await ConfigHandler.SetDefaultServerIndex(_config, group.IndexId);

        _autoSelectLastFullTestUtc = DateTime.UtcNow;
        var best = validRanked[0];
        _pendingSelectIndexId = best.IndexId;
        await ConfigHandler.SaveConfig(_config);
        await RefreshServers();
        Reload();

        var directText = result.DirectSpeed > 0
            ? $", напрямую {result.DirectSpeed:#0.0} МБ/с"
            : string.Empty;

        NoticeManager.Instance.Enqueue(
            $"Автоподбор: {best.Remarks}, {best.Delay} мс, {best.Speed:#0.0} МБ/с; " +
            $"резервов: {Math.Max(0, validRanked.Count - 1)}; проверено: {result.TestedCount}; " +
            $"карантин: {_autoSelectUnavailableIds.Count}{directText}");

        await FinishAutoSelectState(
            "ГОТОВО ✓",
            automatic ? "Автоматическая группа обновлена" : "Автоматический режим активен");
    }

    private void HandleAutoSelectSubscriptionUpdateStarted()
    {
        _autoSelectSubscriptionUpdateInProgress = true;
        _speedtestService?.ExitLoop();
        IsAutoSelectRunning = false;

        if (IsAutoSelectEnabled)
        {
            SetAutoSelectState("SUBSCRIPTION");
        }
    }

    private async Task HandleAutoSelectSubscriptionUpdateCompleted(bool success)
    {
        _autoSelectSubscriptionUpdateInProgress = false;

        if (!success)
        {
            if (!IsAutoSelectEnabled)
            {
                SetAutoSelectState("IDLE");
                return;
            }

            SetAutoSelectState("SUBSCRIPTION");
            await Task.Delay(1_000);
            if (!_autoSelectSubscriptionUpdateInProgress && !IsAutoSelectRunning)
            {
                await AutoSelectServers(true);
            }
            return;
        }

        // A successful subscription refresh is the only automatic event that
        // releases quarantined nodes for a new test.
        _autoSelectUnavailableIds.Clear();
        _config.SpeedTestItem.AutoSelectQuarantinedIds = [];
        _config.SpeedTestItem.AutoSelectScanCursor = 0;
        _autoSelectLastFullTestUtc = DateTime.MinValue;
        await ConfigHandler.SaveConfig(_config);
        await RefreshServers();

        if (!IsAutoSelectEnabled)
        {
            SetAutoSelectState("IDLE");
            return;
        }

        // Debounce scheduled updates when several subscriptions are refreshed
        // one after another.
        SetAutoSelectState("SUBSCRIPTION");
        await Task.Delay(2_000);
        if (!_autoSelectSubscriptionUpdateInProgress
            && IsAutoSelectEnabled
            && !IsAutoSelectRunning)
        {
            await AutoSelectServers(true);
        }
    }

    private void StartAutoSelectMonitor()
    {
        if (!IsAutoSelectEnabled || _autoSelectMonitorCts is not null)
        {
            return;
        }

        _autoSelectMonitorCts = new CancellationTokenSource();
        var token = _autoSelectMonitorCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var minutes = Math.Clamp(_config.SpeedTestItem.AutoSelectMonitorIntervalMinutes, 1, 60);
                    await Task.Delay(TimeSpan.FromMinutes(minutes), token);
                    RxSchedulers.MainThreadScheduler.Schedule(Unit.Default, (scheduler, state) =>
                    {
                        _ = RunAutoSelectHealthCheck();
                        return Disposable.Empty;
                    });
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Logging.SaveLog("AutoSelectMonitor", ex);
                }
            }
        }, token);
    }

    private void StopAutoSelectMonitor()
    {
        try
        {
            _autoSelectMonitorCts?.Cancel();
            _autoSelectMonitorCts?.Dispose();
        }
        catch
        {
        }
        finally
        {
            _autoSelectMonitorCts = null;
        }
    }

    private async Task RunAutoSelectHealthCheck()
    {
        if (!IsAutoSelectEnabled
            || IsAutoSelectRunning
            || _autoSelectSubscriptionUpdateInProgress)
        {
            return;
        }

        var profileItems = await AppManager.Instance.ProfileItems(_config.SubIndexId);
        var group = profileItems?.FirstOrDefault(IsInternalAutoGroup);
        if (group is null || group.IndexId != _config.IndexId)
        {
            await AutoSelectServers(true);
            return;
        }

        var childIds = Utils.String2List(group.GetProtocolExtra().ChildItems) ?? [];
        childIds = childIds
            .Where(id => id.IsNotEmpty() && !_autoSelectUnavailableIds.Contains(id))
            .Distinct()
            .ToList();

        if (childIds.Count == 0)
        {
            await AutoSelectServers(true);
            return;
        }

        var children = (await AppManager.Instance.GetProfileItemsOrderedByIndexIds(childIds))
            .Where(item => !_autoSelectUnavailableIds.Contains(item.IndexId))
            .ToList();

        if (children.Count == 0)
        {
            await AutoSelectServers(true);
            return;
        }

        IsAutoSelectRunning = true;
        SetAutoSelectState("CHECK");
        EnsureAutoSelectService();
        _speedtestService!.RunAutoHealthCheckLoop(children, async result =>
        {
            RxSchedulers.MainThreadScheduler.Schedule(result, (scheduler, state) =>
            {
                _ = HandleAutoSelectHealthResult(state);
                return Disposable.Empty;
            });
            await Task.CompletedTask;
        });
    }

    private async Task HandleAutoSelectHealthResult(AutoSelectHealthResult result)
    {
        if (!IsAutoSelectEnabled || _autoSelectSubscriptionUpdateInProgress)
        {
            IsAutoSelectRunning = false;
            SetAutoSelectState(_autoSelectSubscriptionUpdateInProgress ? "SUBSCRIPTION" : "IDLE");
            return;
        }

        if (!result.DirectInternetAvailable)
        {
            await FinishAutoSelectState("OFFLINE", "Нет прямого интернета; состояние серверов не изменено");
            return;
        }

        foreach (var id in result.UnavailableIds)
        {
            if (id.IsNotEmpty())
            {
                _autoSelectUnavailableIds.Add(id);
            }
        }

        _config.SpeedTestItem.AutoSelectQuarantinedIds =
            _autoSelectUnavailableIds.OrderBy(id => id).ToList();
        await ConfigHandler.SaveConfig(_config);
        await RefreshServers();

        var minimumHealthy = Math.Clamp(_config.SpeedTestItem.AutoSelectMinimumHealthyNodes, 1, 20);
        var fullRetestMinutes = Math.Clamp(_config.SpeedTestItem.AutoSelectFullRetestMinutes, 10, 1_440);
        var fullRetestDue =
            DateTime.UtcNow - _autoSelectLastFullTestUtc >= TimeSpan.FromMinutes(fullRetestMinutes);

        var needsRebuild = result.UnavailableIds.Count > 0
            || result.HealthyCount < minimumHealthy
            || fullRetestDue;

        if (needsRebuild)
        {
            IsAutoSelectRunning = false;
            await AutoSelectServers(true);
            return;
        }

        await FinishAutoSelectState(
            "НОРМА ✓",
            $"Живых серверов: {result.HealthyCount}/{result.TotalCount}; карантин: {_autoSelectUnavailableIds.Count}");
    }

    public void ServerSpeedtestStop()
    {
        _speedtestService?.ExitLoop();
        IsAutoSelectRunning = false;
        SetAutoSelectState("IDLE");
    }

    private async Task Export2ClientConfigAsync(bool blClipboard)
    {
        var item = await AppManager.Instance.GetProfileItem(SelectedProfile.IndexId);
        if (item is null)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectServer);
            return;
        }

        var (context, validatorResult) = await CoreConfigContextBuilder.Build(_config, item);
        if (NoticeManager.Instance.NotifyValidatorResult(validatorResult) && !validatorResult.Success)
        {
            return;
        }

        if (blClipboard)
        {
            var result = await CoreConfigHandler.GenerateClientConfig(context, null);
            if (result.Success != true)
            {
                NoticeManager.Instance.Enqueue(result.Msg);
            }
            else
            {
                await _updateView?.Invoke(EViewAction.SetClipboardData, result.Data);
                NoticeManager.Instance.SendMessage(ResUI.OperationSuccess);
            }
        }
        else
        {
            await _updateView?.Invoke(EViewAction.SaveFileDialog, item);
        }
    }

    public async Task Export2ClientConfigResult(string fileName, ProfileItem item)
    {
        if (fileName.IsNullOrEmpty())
        {
            return;
        }
        var (context, validatorResult) = await CoreConfigContextBuilder.Build(_config, item);
        if (NoticeManager.Instance.NotifyValidatorResult(validatorResult) && !validatorResult.Success)
        {
            return;
        }
        var result = await CoreConfigHandler.GenerateClientConfig(context, fileName);
        if (result.Success != true)
        {
            NoticeManager.Instance.Enqueue(result.Msg);
        }
        else
        {
            NoticeManager.Instance.SendMessageAndEnqueue(string.Format(ResUI.SaveClientConfigurationIn, fileName));
        }
    }

    public async Task Export2ShareUrlAsync(bool blEncode)
    {
        var lstSelected = await GetProfileItems(true);
        if (lstSelected == null)
        {
            return;
        }

        StringBuilder sb = new();
        foreach (var it in lstSelected)
        {
            var url = FmtHandler.GetShareUri(it);
            if (url.IsNullOrEmpty())
            {
                continue;
            }
            sb.Append(url);
            sb.AppendLine();
        }
        if (sb.Length > 0)
        {
            if (blEncode)
            {
                await _updateView?.Invoke(EViewAction.SetClipboardData, Utils.Base64Encode(sb.ToString()));
            }
            else
            {
                await _updateView?.Invoke(EViewAction.SetClipboardData, sb.ToString());
            }
            NoticeManager.Instance.SendMessage(ResUI.BatchExportURLSuccessfully);
        }
    }

    public async Task Export2InnerUrlAsync()
    {
        var lstSelected = await GetProfileItems(true);
        if (lstSelected == null)
        {
            return;
        }

        var result = string.Empty;

        await Task.Run(() =>
        {
            result = InnerFmt.ToUri(lstSelected);
        });

        if (!result.IsNullOrEmpty())
        {
            await _updateView?.Invoke(EViewAction.SetClipboardData, result);
            NoticeManager.Instance.SendMessage(ResUI.BatchExportURLSuccessfully);
        }
        else
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
        }
    }

    #endregion Add Servers

    #region Subscription

    private async Task EditSubAsync(bool blNew)
    {
        SubItem item;
        if (blNew)
        {
            item = new();
        }
        else
        {
            item = await AppManager.Instance.GetSubItem(_config.SubIndexId);
            if (item is null)
            {
                return;
            }
        }
        if (await _updateView?.Invoke(EViewAction.SubEditWindow, item) == true)
        {
            await RefreshSubscriptions();
            await SubSelectedChangedAsync(true);
        }
    }

    private async Task DeleteSubAsync()
    {
        var item = await AppManager.Instance.GetSubItem(_config.SubIndexId);
        if (item is null)
        {
            return;
        }

        if (await _updateView?.Invoke(EViewAction.ShowYesNo, null) == false)
        {
            return;
        }
        await ConfigHandler.DeleteSubItem(_config, item.Id);

        await RefreshSubscriptions();
        await SubSelectedChangedAsync(true);
    }

    #endregion Subscription
}
