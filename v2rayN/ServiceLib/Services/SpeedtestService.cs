using ServiceLib.UdpTest;

namespace ServiceLib.Services;

public class SpeedtestService(Config config, Func<SpeedTestResult, Task> updateFunc)
{
    private static readonly string _tag = "SpeedtestService";
    private readonly Config? _config = config;
    private readonly Func<SpeedTestResult, Task>? _updateFunc = updateFunc;
    private static readonly ConcurrentBag<string> _lstExitLoop = [];
    private readonly int _speedTestPageSize = config.SpeedTestItem.SpeedTestPageSize ?? Global.SpeedTestPageSize;
    private readonly TimeSpan _delayInterval = TimeSpan.FromSeconds(config.SpeedTestItem.SpeedTestDelayInterval ?? 1);

    public void RunLoop(ESpeedActionType actionType, List<ProfileItem> selecteds)
    {
        Task.Run(async () =>
        {
            await RunAsync(actionType, selecteds);
            await ProfileExManager.Instance.SaveTo();
            await UpdateFunc("", ResUI.SpeedtestingCompleted);
        });
    }


    public void RunAutoSelectLoop(
        List<ProfileItem> selecteds,
        Func<AutoSelectResult, Task> completed,
        Func<string, Task>? statusChanged = null)
    {
        Task.Run(async () =>
        {
            var exitLoopKey = Utils.GetGuid(false);
            _lstExitLoop.Add(exitLoopKey);
            AutoSelectResult result;

            try
            {
                result = await RunAutoSelectAsync(selecteds, exitLoopKey, statusChanged);
                await ProfileExManager.Instance.SaveTo();
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
                result = new AutoSelectResult { ErrorMessage = ex.Message };
            }

            if (!ShouldStopTest(exitLoopKey))
            {
                await completed(result);
            }
            await UpdateFunc("", ResUI.SpeedtestingCompleted);
        });
    }

    public void RunAutoHealthCheckLoop(List<ProfileItem> selecteds, Func<AutoSelectHealthResult, Task> completed)
    {
        Task.Run(async () =>
        {
            var exitLoopKey = Utils.GetGuid(false);
            _lstExitLoop.Add(exitLoopKey);
            AutoSelectHealthResult result;

            try
            {
                result = await RunAutoHealthCheckAsync(selecteds, exitLoopKey);
                await ProfileExManager.Instance.SaveTo();
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
                result = new AutoSelectHealthResult();
            }

            if (!ShouldStopTest(exitLoopKey))
            {
                await completed(result);
            }
        });
    }

    public void ExitLoop()
    {
        if (!_lstExitLoop.IsEmpty)
        {
            _ = UpdateFunc("", ResUI.SpeedtestingStop);

            _lstExitLoop.Clear();
        }
    }

    private static bool ShouldStopTest(string exitLoopKey)
    {
        return _lstExitLoop.All(p => p != exitLoopKey);
    }

    private async Task RunAsync(ESpeedActionType actionType, List<ProfileItem> selecteds)
    {
        var exitLoopKey = Utils.GetGuid(false);
        _lstExitLoop.Add(exitLoopKey);

        var lstSelected = await GetClearItem(actionType, selecteds);

        switch (actionType)
        {
            case ESpeedActionType.Tcping:
                await RunTcpingAsync(lstSelected, exitLoopKey);
                break;

            case ESpeedActionType.Realping:
                await RunRealPingBatchAsync(lstSelected, exitLoopKey);
                break;

            case ESpeedActionType.UdpTest:
                await RunUdpTestBatchAsync(lstSelected, exitLoopKey);
                break;

            case ESpeedActionType.Speedtest:
                await RunMixedTestAsync(lstSelected, 1, true, exitLoopKey);
                break;

            case ESpeedActionType.Mixedtest:
                await RunMixedTestAsync(lstSelected, _config.SpeedTestItem.MixedConcurrencyCount, true, exitLoopKey);
                break;
        }
    }

    private async Task<AutoSelectResult> RunAutoSelectAsync(
        List<ProfileItem> selecteds,
        string exitLoopKey,
        Func<string, Task>? statusChanged)
    {
        if (statusChanged is not null)
        {
            await statusChanged("DIRECT");
        }

        var direct = await CheckDirectInternetAsync(true);
        if (!direct.Available)
        {
            return new AutoSelectResult
            {
                DirectInternetAvailable = false,
                ErrorMessage = "Direct internet check failed. Existing reserve group was not changed.",
            };
        }

        var source = selecteds
            .Where(item => item.IndexId.IsNotEmpty()
                && !item.ConfigType.IsComplexType()
                && item.ConfigType != EConfigType.Custom
                && item.Port > 0)
            .GroupBy(item => item.IndexId)
            .Select(group => group.First())
            .ToList();

        if (source.Count == 0)
        {
            return new AutoSelectResult
            {
                DirectInternetAvailable = true,
                DirectSpeed = direct.Speed,
                ErrorMessage = "No servers to test.",
            };
        }

        var batchSize = Math.Clamp(_config.SpeedTestItem.AutoSelectPingBatchSize, 1, 20);
        var maxPerCycle = Math.Clamp(_config.SpeedTestItem.AutoSelectMaxServersPerCycle, 20, 1_000);
        var candidateCount = Math.Clamp(_config.SpeedTestItem.AutoSelectCandidateCount, 1, 50);
        var reserveCount = Math.Clamp(_config.SpeedTestItem.AutoSelectReserveCount, 0, 19);
        var minimumTarget = Math.Max(candidateCount, reserveCount + 1);
        var targetReachable = Math.Clamp(
            _config.SpeedTestItem.AutoSelectTargetReachableNodes,
            Math.Min(minimumTarget, 50),
            50);

        var configuredCursor = _config.SpeedTestItem.AutoSelectScanCursor;
        var startCursor = configuredCursor >= 0 ? configuredCursor % source.Count : 0;
        var windowCount = Math.Min(maxPerCycle, source.Count);

        var scanProfiles = Enumerable.Range(0, windowCount)
            .Select(offset => source[(startCursor + offset) % source.Count])
            .ToList();

        if (statusChanged is not null)
        {
            await statusChanged("PING");
        }

        var reachableById = new Dictionary<string, ServerTestItem>();
        var unavailableIds = new HashSet<string>();
        var testedCount = 0;
        var consumedCount = 0;

        foreach (var batchProfiles in scanProfiles.Chunk(batchSize))
        {
            if (ShouldStopTest(exitLoopKey))
            {
                break;
            }

            var rawBatch = batchProfiles.ToList();
            consumedCount += rawBatch.Count;

            var batchItems = await GetClearItem(ESpeedActionType.Realping, rawBatch);
            if (batchItems.Count == 0)
            {
                continue;
            }

            await RunAutoPingBatchWithRetryAsync(batchItems, exitLoopKey);
            if (ShouldStopTest(exitLoopKey))
            {
                break;
            }

            var metrics = (await ProfileExManager.Instance.GetProfileExs())
                .Where(item => item.IndexId.IsNotEmpty())
                .GroupBy(item => item.IndexId)
                .ToDictionary(group => group.Key, group => group.Last());

            foreach (var item in batchItems)
            {
                var id = item.IndexId ?? string.Empty;
                if (id.IsNullOrEmpty())
                {
                    continue;
                }

                var delay = metrics.GetValueOrDefault(id)?.Delay ?? -1;
                if (delay > 0)
                {
                    reachableById[id] = item;
                    unavailableIds.Remove(id);
                }
                else
                {
                    unavailableIds.Add(id);
                }
            }

            testedCount += batchItems.Count;
            await UpdateFunc(
                "",
                $"[AutoSelect] PING {testedCount}/{windowCount}; reachable {reachableById.Count}/{targetReachable}");

            if (reachableById.Count >= targetReachable)
            {
                break;
            }

            await Task.Delay(300);
        }

        var nextCursor = source.Count > 0
            ? (startCursor + Math.Max(consumedCount, 1)) % source.Count
            : 0;

        if (ShouldStopTest(exitLoopKey))
        {
            return new AutoSelectResult
            {
                DirectInternetAvailable = true,
                DirectSpeed = direct.Speed,
                TestedCount = testedCount,
                NextScanCursor = nextCursor,
                ReachableCount = reachableById.Count,
                UnavailableIds = unavailableIds.ToList(),
            };
        }

        if (reachableById.Count == 0)
        {
            return new AutoSelectResult
            {
                DirectInternetAvailable = true,
                DirectSpeed = direct.Speed,
                TestedCount = testedCount,
                NextScanCursor = nextCursor,
                ReachableCount = 0,
                UnavailableIds = unavailableIds.ToList(),
                ErrorMessage = $"No reachable servers in {testedCount} tested nodes.",
            };
        }

        var currentMetrics = (await ProfileExManager.Instance.GetProfileExs())
            .Where(item => item.IndexId.IsNotEmpty())
            .GroupBy(item => item.IndexId)
            .ToDictionary(group => group.Key, group => group.Last());

        var maxPing = Math.Clamp(_config.SpeedTestItem.AutoSelectMaxPingMs, 50, 10_000);
        var reachable = reachableById.Values
            .OrderBy(item => currentMetrics.GetValueOrDefault(item.IndexId)?.Delay ?? int.MaxValue)
            .ToList();

        var candidates = reachable
            .Where(item => (currentMetrics.GetValueOrDefault(item.IndexId)?.Delay ?? int.MaxValue) <= maxPing)
            .Take(candidateCount)
            .ToList();

        if (candidates.Count == 0)
        {
            candidates = reachable.Take(candidateCount).ToList();
        }

        var delaysBeforeSpeed = candidates
            .Where(item => item.IndexId.IsNotEmpty())
            .ToDictionary(
                item => item.IndexId!,
                item => currentMetrics.GetValueOrDefault(item.IndexId)?.Delay ?? -1);

        foreach (var item in candidates)
        {
            await UpdateFunc(item.IndexId, "", ResUI.SpeedtestingWait);
            ProfileExManager.Instance.SetTestSpeed(item.IndexId, 0);
        }

        if (statusChanged is not null)
        {
            await statusChanged("SPEED");
        }

        await UpdateFunc("", $"[AutoSelect] Stable speed test: {candidates.Count} candidates, concurrency 1");
        await RunMixedTestAsync(candidates, 1, true, exitLoopKey);

        if (ShouldStopTest(exitLoopKey))
        {
            return new AutoSelectResult
            {
                DirectInternetAvailable = true,
                DirectSpeed = direct.Speed,
                TestedCount = testedCount,
                NextScanCursor = nextCursor,
                ReachableCount = reachableById.Count,
                UnavailableIds = unavailableIds.ToList(),
            };
        }

        currentMetrics = (await ProfileExManager.Instance.GetProfileExs())
            .Where(item => item.IndexId.IsNotEmpty())
            .GroupBy(item => item.IndexId)
            .ToDictionary(group => group.Key, group => group.Last());

        var scored = candidates
            .Select(item =>
            {
                var id = item.IndexId ?? string.Empty;
                var metric = currentMetrics.GetValueOrDefault(id);
                var measuredDelay = metric?.Delay ?? -1;
                var fallbackDelay = delaysBeforeSpeed.GetValueOrDefault(id, -1);

                return new AutoSelectCandidate
                {
                    IndexId = id,
                    Remarks = item.Profile?.Remarks ?? string.Empty,
                    CoreType = item.CoreType,
                    Delay = measuredDelay > 0 ? measuredDelay : fallbackDelay,
                    Speed = metric?.Speed ?? 0,
                };
            })
            .Where(item => item.IndexId.IsNotEmpty() && item.Delay > 0)
            .ToList();

        if (scored.Count == 0)
        {
            return new AutoSelectResult
            {
                DirectInternetAvailable = true,
                DirectSpeed = direct.Speed,
                TestedCount = testedCount,
                NextScanCursor = nextCursor,
                ReachableCount = reachableById.Count,
                UnavailableIds = unavailableIds.ToList(),
                ErrorMessage = "Reachable servers were found, but their final metrics could not be read.",
            };
        }

        var maxSpeed = scored.Max(item => item.Speed);
        var minDelay = scored.Min(item => item.Delay);
        var speedWeight = Math.Clamp(_config.SpeedTestItem.AutoSelectSpeedWeight, 0, 1);
        var pingWeight = Math.Clamp(_config.SpeedTestItem.AutoSelectPingWeight, 0, 1);
        var weightSum = speedWeight + pingWeight;

        if (weightSum <= 0)
        {
            speedWeight = 0.75;
            pingWeight = 0.25;
            weightSum = 1;
        }

        speedWeight /= weightSum;
        pingWeight /= weightSum;

        foreach (var item in scored)
        {
            var pingScore = minDelay / (double)item.Delay;
            if (maxSpeed > 0)
            {
                var speedScore = (double)(item.Speed / maxSpeed);
                item.Score = speedWeight * speedScore + pingWeight * pingScore;
            }
            else
            {
                // A blocked speed-test URL must not invalidate a server that
                // already passed two real requests through its own local proxy.
                item.Score = pingScore;
            }
        }

        var ranked = scored
            .OrderByDescending(item => item.Score)
            .ThenByDescending(item => item.Speed)
            .ThenBy(item => item.Delay)
            .ToList();

        var bestCore = ranked[0].CoreType;
        var groupSize = Math.Clamp(reserveCount + 1, 1, 20);
        ranked = ranked
            .Where(item => item.CoreType == bestCore)
            .Take(groupSize)
            .ToList();

        return new AutoSelectResult
        {
            Ranked = ranked,
            DirectInternetAvailable = true,
            DirectSpeed = direct.Speed,
            TestedCount = testedCount,
            NextScanCursor = nextCursor,
            ReachableCount = reachableById.Count,
            UnavailableIds = unavailableIds.ToList(),
        };
    }

    private async Task<AutoSelectHealthResult> RunAutoHealthCheckAsync(
        List<ProfileItem> selecteds,
        string exitLoopKey)
    {
        var direct = await CheckDirectInternetAsync(false);
        if (!direct.Available)
        {
            return new AutoSelectHealthResult
            {
                DirectInternetAvailable = false,
                TotalCount = selecteds.Count,
            };
        }

        var items = await GetClearItem(
            ESpeedActionType.Realping,
            selecteds.Take(20).ToList());

        await RunAutoPingBatchWithRetryAsync(items, exitLoopKey);
        if (ShouldStopTest(exitLoopKey))
        {
            return new AutoSelectHealthResult
            {
                DirectInternetAvailable = true,
                TotalCount = items.Count,
            };
        }

        var metrics = (await ProfileExManager.Instance.GetProfileExs())
            .Where(item => item.IndexId.IsNotEmpty())
            .GroupBy(item => item.IndexId)
            .ToDictionary(group => group.Key, group => group.Last());

        var unavailable = items
            .Where(item => (metrics.GetValueOrDefault(item.IndexId)?.Delay ?? -1) <= 0)
            .Select(item => item.IndexId ?? string.Empty)
            .Where(id => id.IsNotEmpty())
            .Distinct()
            .ToList();

        return new AutoSelectHealthResult
        {
            DirectInternetAvailable = true,
            TotalCount = items.Count,
            HealthyCount = Math.Max(0, items.Count - unavailable.Count),
            UnavailableIds = unavailable,
        };
    }

    private async Task RunAutoPingBatchWithRetryAsync(
        List<ServerTestItem> items,
        string exitLoopKey)
    {
        if (items.Count == 0 || ShouldStopTest(exitLoopKey))
        {
            return;
        }

        var started = await RunRealPingAsync(items, exitLoopKey);
        if (!started && items.Count > 1 && !ShouldStopTest(exitLoopKey))
        {
            // A malformed node must not poison the whole batch. Fall back to
            // isolated checks only when the shared test core could not start.
            foreach (var item in items)
            {
                if (ShouldStopTest(exitLoopKey))
                {
                    return;
                }

                await RunRealPingAsync([item], exitLoopKey);
            }
        }

        if (ShouldStopTest(exitLoopKey))
        {
            return;
        }

        var metrics = (await ProfileExManager.Instance.GetProfileExs())
            .Where(item => item.IndexId.IsNotEmpty())
            .GroupBy(item => item.IndexId)
            .ToDictionary(group => group.Key, group => group.Last());

        var failed = items
            .Where(item => (metrics.GetValueOrDefault(item.IndexId)?.Delay ?? -1) <= 0)
            .ToList();

        if (failed.Count == 0)
        {
            return;
        }

        await Task.Delay(500);

        foreach (var item in failed)
        {
            await UpdateFunc(item.IndexId, ResUI.Speedtesting, "");
        }

        var retryStarted = await RunRealPingAsync(failed, exitLoopKey);
        if (!retryStarted && failed.Count > 1 && !ShouldStopTest(exitLoopKey))
        {
            foreach (var item in failed)
            {
                if (ShouldStopTest(exitLoopKey))
                {
                    return;
                }

                await RunRealPingAsync([item], exitLoopKey);
            }
        }
    }

    private async Task<(bool Available, decimal Speed)> CheckDirectInternetAsync(bool measureSpeed)
    {
        var timeoutSeconds = Math.Clamp(_config.SpeedTestItem.AutoSelectDirectCheckTimeoutSeconds, 5, 60);
        var targetBytes = Math.Clamp(_config.SpeedTestItem.AutoSelectDirectCheckBytes, 256_000, 10_000_000);

        async Task<HttpResponseMessage?> OpenDirectAsync(HttpClient client, string url, CancellationToken token)
        {
            try
            {
                var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
                if (response.IsSuccessStatusCode)
                {
                    return response;
                }
                response.Dispose();
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
            }
            return null;
        }

        try
        {
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                Proxy = null,
                AllowAutoRedirect = true,
                ConnectTimeout = TimeSpan.FromSeconds(Math.Min(timeoutSeconds, 10)),
            };
            using var client = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            client.DefaultRequestHeaders.UserAgent.TryParseAdd(Utils.GetVersion(false));

            // First prove that the local connection itself works without using
            // the system proxy or the selected v2rayN node.
            var connectivityUrls = new[]
            {
                _config.SpeedTestItem.AutoSelectDirectCheckUrl,
                "https://www.msftconnecttest.com/connecttest.txt",
                "https://www.gstatic.com/generate_204",
            }
            .Where(url => url.IsNotEmpty())
            .Distinct()
            .ToList();

            var directAvailable = false;
            foreach (var url in connectivityUrls)
            {
                using var connectivityCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
                using var response = await OpenDirectAsync(client, url, connectivityCts.Token);
                if (response is not null)
                {
                    directAvailable = true;
                    break;
                }
            }

            if (!directAvailable)
            {
                return (false, 0);
            }
            if (!measureSpeed)
            {
                return (true, 0);
            }

            // The speed baseline is best-effort. A blocked download endpoint
            // must not be confused with a complete loss of direct internet.
            using var speedCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var speedResponse = await OpenDirectAsync(client, _config.SpeedTestItem.SpeedTestUrl, speedCts.Token);
            if (speedResponse is null)
            {
                return (true, 0);
            }

            await using var stream = await speedResponse.Content.ReadAsStreamAsync(speedCts.Token);
            var buffer = new byte[64 * 1024];
            long total = 0;
            var timer = Stopwatch.StartNew();
            while (total < targetBytes)
            {
                var remaining = (int)Math.Min(buffer.Length, targetBytes - total);
                var read = await stream.ReadAsync(buffer.AsMemory(0, remaining), speedCts.Token);
                if (read <= 0)
                {
                    break;
                }
                total += read;
            }
            timer.Stop();

            var seconds = Math.Max(timer.Elapsed.TotalSeconds, 0.001);
            var speed = (decimal)(total / 1024d / 1024d / seconds);
            return (true, speed);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return (false, 0);
        }
    }

    private async Task<List<ServerTestItem>> GetClearItem(ESpeedActionType actionType, List<ProfileItem> selecteds)
    {
        var lstSelected = new List<ServerTestItem>(selecteds.Count);
        var ids = selecteds.Where(it => !it.IndexId.IsNullOrEmpty()
            && it.ConfigType != EConfigType.Custom
            && (it.ConfigType.IsComplexType() || it.Port > 0))
            .Select(it => it.IndexId)
            .ToList();
        var profileMap = await AppManager.Instance.GetProfileItemsByIndexIdsAsMap(ids);
        for (var i = 0; i < selecteds.Count; i++)
        {
            var it = selecteds[i];
            if (it.ConfigType == EConfigType.Custom)
            {
                continue;
            }

            if (!it.ConfigType.IsComplexType() && it.Port <= 0)
            {
                continue;
            }

            var profile = profileMap.GetValueOrDefault(it.IndexId, it);
            lstSelected.Add(new ServerTestItem()
            {
                IndexId = it.IndexId,
                Address = it.Address,
                Port = it.Port,
                ConfigType = it.ConfigType,
                QueueNum = i,
                Profile = profile,
                CoreType = AppManager.Instance.GetCoreType(profile, it.ConfigType),
            });
        }

        //clear test result
        foreach (var it in lstSelected)
        {
            switch (actionType)
            {
                case ESpeedActionType.Tcping:
                case ESpeedActionType.Realping:
                case ESpeedActionType.UdpTest:
                    await UpdateFunc(it.IndexId, ResUI.Speedtesting, "");
                    ProfileExManager.Instance.SetTestDelay(it.IndexId, 0);
                    break;

                case ESpeedActionType.Speedtest:
                    await UpdateFunc(it.IndexId, "", ResUI.SpeedtestingWait);
                    ProfileExManager.Instance.SetTestSpeed(it.IndexId, 0);
                    break;

                case ESpeedActionType.Mixedtest:
                    await UpdateFunc(it.IndexId, ResUI.Speedtesting, ResUI.SpeedtestingWait);
                    ProfileExManager.Instance.SetTestDelay(it.IndexId, 0);
                    ProfileExManager.Instance.SetTestSpeed(it.IndexId, 0);
                    break;
            }
        }

        if (lstSelected.Count > 1 && (actionType == ESpeedActionType.Speedtest || actionType == ESpeedActionType.Mixedtest))
        {
            NoticeManager.Instance.Enqueue(ResUI.SpeedtestingPressEscToExit);
        }

        return lstSelected;
    }

    private async Task RunTcpingAsync(List<ServerTestItem> selecteds, string exitLoopKey)
    {
        var pageSize = Math.Min(selecteds.Count, _speedTestPageSize);
        var lstBatch = GetTestBatchItem(selecteds, pageSize);

        foreach (var lst in lstBatch)
        {
            if (ShouldStopTest(exitLoopKey))
            {
                await UpdateFunc("", ResUI.SpeedtestingSkip);
                return;
            }

            List<Task> tasks = [];

            foreach (var it in lst)
            {
                if (ShouldStopTest(exitLoopKey))
                {
                    return;
                }

                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        var responseTime = await GetTcpingTime(it.Address, it.Port);

                        ProfileExManager.Instance.SetTestDelay(it.IndexId, responseTime);
                        await UpdateFunc(it.IndexId, responseTime.ToString());
                    }
                    catch (Exception ex)
                    {
                        Logging.SaveLog(_tag, ex);
                    }
                }));
            }

            await Task.WhenAll(tasks);

            if (ShouldStopTest(exitLoopKey))
            {
                return;
            }

            await Task.Delay(_delayInterval);
        }
    }

    private async Task RunRealPingBatchAsync(List<ServerTestItem> lstSelected, string exitLoopKey, int pageSize = 0)
    {
        if (pageSize <= 0)
        {
            pageSize = Math.Min(lstSelected.Count, _speedTestPageSize);
        }
        var lstTest = GetTestBatchItem(lstSelected, pageSize);

        List<ServerTestItem> lstFailed = [];
        foreach (var lst in lstTest)
        {
            var ret = await RunRealPingAsync(lst, exitLoopKey);
            if (ret == false)
            {
                lstFailed.AddRange(lst);
            }
            await Task.Delay(_delayInterval);
        }

        //Retest the failed part
        var pageSizeNext = pageSize / 2;
        if (lstFailed.Count > 0 && pageSizeNext > 0)
        {
            if (ShouldStopTest(exitLoopKey))
            {
                await UpdateFunc("", ResUI.SpeedtestingSkip);
                return;
            }

            await UpdateFunc("", string.Format(ResUI.SpeedtestingTestFailedPart, lstFailed.Count));

            if (pageSizeNext > _config.SpeedTestItem.MixedConcurrencyCount)
            {
                await RunRealPingBatchAsync(lstFailed, exitLoopKey, pageSizeNext);
            }
            else
            {
                await RunMixedTestAsync(lstSelected, _config.SpeedTestItem.MixedConcurrencyCount, false, exitLoopKey);
            }
        }
    }

    private async Task<bool> RunRealPingAsync(List<ServerTestItem> selecteds, string exitLoopKey)
    {
        ProcessService processService = null;
        try
        {
            processService = await CoreManager.Instance.LoadCoreConfigSpeedtest(selecteds);
            if (processService is null)
            {
                return false;
            }
            await Task.Delay(1000);

            List<Task> tasks = [];
            foreach (var it in selecteds)
            {
                if (!it.AllowTest)
                {
                    await UpdateFunc(it.IndexId, ResUI.SpeedtestingSkip);
                    continue;
                }

                if (ShouldStopTest(exitLoopKey))
                {
                    return false;
                }

                tasks.Add(Task.Run(async () =>
                {
                    await DoRealPing(it);
                }));
            }
            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            if (processService != null)
            {
                await processService?.StopAsync();
            }
        }
        return true;
    }

    private async Task RunUdpTestBatchAsync(List<ServerTestItem> lstSelected, string exitLoopKey, int pageSize = 0)
    {
        if (pageSize <= 0)
        {
            pageSize = Math.Min(lstSelected.Count, _speedTestPageSize);
        }
        var lstTest = GetTestBatchItem(lstSelected, pageSize);

        List<ServerTestItem> lstFailed = [];
        foreach (var lst in lstTest)
        {
            var ret = await RunUdpTestAsync(lst, exitLoopKey);
            if (ret == false)
            {
                lstFailed.AddRange(lst);
            }
            await Task.Delay(_delayInterval);
        }

        //Retest the failed part
        if (lstFailed.Count > 0)
        {
            if (ShouldStopTest(exitLoopKey))
            {
                await UpdateFunc("", ResUI.SpeedtestingSkip);
                return;
            }

            await UpdateFunc("", string.Format(ResUI.SpeedtestingTestFailedPart, lstFailed.Count));

            await RunUdpTestAsync(lstFailed, exitLoopKey);
        }
    }

    private async Task<bool> RunUdpTestAsync(List<ServerTestItem> selecteds, string exitLoopKey)
    {
        ProcessService processService = null;
        try
        {
            processService = await CoreManager.Instance.LoadCoreConfigSpeedtest(selecteds);
            if (processService is null)
            {
                return false;
            }
            await Task.Delay(1000);

            List<Task> tasks = [];
            foreach (var it in selecteds)
            {
                if (!it.AllowTest)
                {
                    continue;
                }

                if (ShouldStopTest(exitLoopKey))
                {
                    return false;
                }

                tasks.Add(Task.Run(async () =>
                {
                    await DoUdpTest(it);
                }));
            }
            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            if (processService != null)
            {
                await processService?.StopAsync();
            }
        }
        return true;
    }

    private async Task RunMixedTestAsync(List<ServerTestItem> selecteds, int concurrencyCount, bool blSpeedTest, string exitLoopKey)
    {
        using var concurrencySemaphore = new SemaphoreSlim(concurrencyCount);
        var downloadHandle = new DownloadService();
        List<Task> tasks = [];
        foreach (var it in selecteds)
        {
            if (ShouldStopTest(exitLoopKey))
            {
                await UpdateFunc(it.IndexId, "", ResUI.SpeedtestingSkip);
                continue;
            }
            await concurrencySemaphore.WaitAsync();

            tasks.Add(Task.Run(async () =>
            {
                ProcessService processService = null;
                try
                {
                    processService = await CoreManager.Instance.LoadCoreConfigSpeedtest(it);
                    if (processService is null)
                    {
                        await UpdateFunc(it.IndexId, "", ResUI.FailedToRunCore);
                        return;
                    }

                    await Task.Delay(1000);

                    var delay = await DoRealPing(it);
                    if (blSpeedTest)
                    {
                        if (ShouldStopTest(exitLoopKey))
                        {
                            await UpdateFunc(it.IndexId, "", ResUI.SpeedtestingSkip);
                            return;
                        }

                        if (delay > 0)
                        {
                            await DoSpeedTest(downloadHandle, it);
                        }
                        else
                        {
                            await UpdateFunc(it.IndexId, "", ResUI.SpeedtestingSkip);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logging.SaveLog(_tag, ex);
                }
                finally
                {
                    if (processService != null)
                    {
                        await processService?.StopAsync();
                    }
                    concurrencySemaphore.Release();
                }
            }));
        }
        await Task.WhenAll(tasks);
    }

    private async Task<int> DoRealPing(ServerTestItem it)
    {
        var webProxy = new WebProxy($"socks5://{Global.Loopback}:{it.Port}");
        var responseTime = await ConnectionHandler.GetRealPingTime(webProxy);

        ProfileExManager.Instance.SetTestDelay(it.IndexId, responseTime);
        await UpdateFunc(it.IndexId, responseTime.ToString());

        if (responseTime > 0)
        {
            var ipInfo = await ConnectionHandler.GetIPInfo(webProxy);
            var ipStr = ipInfo?.ToString() ?? Global.None;
            ProfileExManager.Instance.SetTestIpInfo(it.IndexId, ipStr);
            await UpdateIpInfoFunc(it.IndexId, ipStr);
        }
        else
        {
            await UpdateIpInfoFunc(it.IndexId, ResUI.SpeedtestingSkip);
        }

        return responseTime;
    }

    private async Task DoSpeedTest(DownloadService downloadHandle, ServerTestItem it)
    {
        await UpdateFunc(it.IndexId, "", ResUI.Speedtesting);

        var webProxy = new WebProxy($"socks5://{Global.Loopback}:{it.Port}");
        var url = _config.SpeedTestItem.SpeedTestUrl;
        var timeout = _config.SpeedTestItem.SpeedTestTimeout;
        await downloadHandle.DownloadDataAsync(url, webProxy, timeout, async (success, msg) =>
        {
            decimal.TryParse(msg, out var dec);
            if (dec > 0)
            {
                ProfileExManager.Instance.SetTestSpeed(it.IndexId, dec);
            }
            await UpdateFunc(it.IndexId, "", msg);
        });
    }

    private async Task<int> DoUdpTest(ServerTestItem it)
    {
        var udpService = UdpTestService.CreateFromTarget(_config?.SpeedTestItem.UdpTestTarget, out var udpTestUrl);
        var responseTime = -1;
        try
        {
            responseTime = (int)(await udpService.SendUdpRequestAsync(udpTestUrl, it.Port, TimeSpan.FromSeconds(5))).TotalMilliseconds;
        }
        catch
        {
            // ignored
        }

        ProfileExManager.Instance.SetTestDelay(it.IndexId, responseTime);
        await UpdateFunc(it.IndexId, responseTime.ToString());
        return responseTime;
    }

    private async Task<int> GetTcpingTime(string url, int port)
    {
        var responseTime = -1;

        if (!IPAddress.TryParse(url, out var ipAddress))
        {
            var ipHostInfo = await Dns.GetHostEntryAsync(url);
            ipAddress = ipHostInfo.AddressList.First();
        }

        IPEndPoint endPoint = new(ipAddress, port);
        using Socket clientSocket = new(endPoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);

        var timer = Stopwatch.StartNew();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await clientSocket.ConnectAsync(endPoint, cts.Token).ConfigureAwait(false);
            responseTime = (int)timer.ElapsedMilliseconds;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            timer.Stop();
        }
        return responseTime;
    }

    private List<List<ServerTestItem>> GetTestBatchItem(List<ServerTestItem> lstSelected, int pageSize)
    {
        List<List<ServerTestItem>> lstTest = [];
        var lst1 = lstSelected.Where(t => t.CoreType == ECoreType.Xray).ToList();
        var lst2 = lstSelected.Where(t => t.CoreType == ECoreType.sing_box).ToList();

        for (var num = 0; num < (int)Math.Ceiling(lst1.Count * 1.0 / pageSize); num++)
        {
            lstTest.Add(lst1.Skip(num * pageSize).Take(pageSize).ToList());
        }
        for (var num = 0; num < (int)Math.Ceiling(lst2.Count * 1.0 / pageSize); num++)
        {
            lstTest.Add(lst2.Skip(num * pageSize).Take(pageSize).ToList());
        }

        return lstTest;
    }

    private async Task UpdateFunc(string indexId, string delay, string speed = "")
    {
        await _updateFunc?.Invoke(new() { IndexId = indexId, Delay = delay, Speed = speed });
        if (indexId.IsNotEmpty() && speed.IsNotEmpty())
        {
            ProfileExManager.Instance.SetTestMessage(indexId, speed);
        }
    }

    private async Task UpdateIpInfoFunc(string indexId, string ip)
    {
        await _updateFunc?.Invoke(new() { IndexId = indexId, IpInfo = ip });
    }
}
