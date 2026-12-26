using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace ChinaClock
{
    // 单航班刷新、按订阅保留最后一次成功值、后台线程不直接接触 WinForms。
    // 每个批次拥有独立的取消令牌。停止后不能再查询下一项，也不能提交旧结果。
    internal sealed class QuotaService : IDisposable
    {
        private readonly object _gate = new object();
        private readonly IQuotaDataSource _source;
        private readonly string _sourceName;
        private QuotaSourceResult[] _rows = new QuotaSourceResult[0];
        private QuotaSourceInfo[] _sources = new QuotaSourceInfo[0];
        private CancellationTokenSource _active;
        private bool _restartPending;
        private bool _disposed;
        private DateTime _nextRefreshUtc;
        private DateTime _lastSuccessUtc;
        private string _discoveryError = "";

        public event EventHandler Changed;

        public QuotaService() : this(false) { }

        internal QuotaService(bool demoMode) : this(demoMode
            ? (IQuotaDataSource)new QuotaDemoSource.Adapter() : new QuotaPluginRegistry(), demoMode) { }

        internal QuotaService(IQuotaDataSource source, bool demoMode)
        {
            _source = source;
            QuotaPluginRegistry registry = source as QuotaPluginRegistry;
            _sourceName = registry == null ? "额度来源" : registry.DisplayName;
            IsDemo = demoMode;
            _nextRefreshUtc = demoMode ? DateTime.UtcNow.AddMinutes(Settings.QuotaRefreshMinutes) : DateTime.MinValue;
            if (demoMode)
            {
                QuotaSourceInfo[] sources = _source.GetSources();
                _rows = QueryAll(_source, sources, new QuotaSourceResult[0]);
                _sources = sources;
                _lastSuccessUtc = DateTime.UtcNow;
            }
        }

        public bool IsDemo { get; private set; }
        internal bool IsDisposed { get { lock (_gate) return _disposed; } }

        public QuotaSnapshot[] Items
        {
            get
            {
                lock (_gate)
                {
                    List<QuotaSnapshot> items = new List<QuotaSnapshot>();
                    foreach (QuotaSourceResult row in _rows) items.AddRange(row.Items);
                    return items.ToArray();
                }
            }
        }

        public QuotaSourceResult[] Rows
        {
            get { lock (_gate) return (QuotaSourceResult[])_rows.Clone(); }
        }

        public bool IsRefreshing
        {
            get { lock (_gate) return !_disposed && _active != null; }
        }

        public DateTime LastSuccessUtc { get { lock (_gate) return _lastSuccessUtc; } }
        internal DateTime NextRefreshUtc { get { lock (_gate) return _nextRefreshUtc; } }

        public string StatusText
        {
            get
            {
                lock (_gate)
                {
                    if (_disposed) return "订阅额度已停用";
                    if (_active != null) return IsDemo ? "正在刷新演示数据…" : "正在查询已选订阅…";
                    if (IsDemo)
                        return "演示数据 · 更新于 " + MainClock.ConvertFromUtc(_lastSuccessUtc).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                    if (_discoveryError.Length > 0) return _sourceName + " · " + _discoveryError;
                    if (_rows.Length == 0)
                    {
                        if (_sources.Length == 0) return "未发现已启用的额度来源";
                        QuotaSourceInfo[] selected = QuotaSourceSelection.Select(
                            _sources, Settings.QuotaProviderInstanceIds, Settings.QuotaProviderSelectionSaved);
                        if (selected.Length == 0) return "未选择订阅 · 可在设置中勾选";
                        if (_lastSuccessUtc == DateTime.MinValue) return "已选 " + selected.Length + " 个订阅 · 等待首次查询";
                        return "已选 " + selected.Length + " 个订阅";
                    }
                    int errors = 0;
                    foreach (QuotaSourceResult row in _rows) if (row.Error.Length > 0) errors++;
                    if (_lastSuccessUtc == DateTime.MinValue)
                        return errors > 0 ? errors + " 个来源查询失败 · 请刷新重试" : _sourceName + " · 等待首次查询";
                    string status = _sourceName + " · 更新于 " + MainClock.ConvertFromUtc(_lastSuccessUtc).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                    return errors > 0 ? status + " · " + errors + " 个失败" : status;
                }
            }
        }

        internal QuotaSourceInfo[] GetAvailableSources(out string error)
        {
            QuotaSourceInfo[] sources;
            try { sources = _source.GetSources(); }
            catch (Exception ex)
            {
                error = SafeError(ex);
                lock (_gate) if (!_disposed) _discoveryError = error;
                return new QuotaSourceInfo[0];
            }
            lock (_gate)
            {
                if (_disposed) { error = ""; return new QuotaSourceInfo[0]; }
                _sources = sources;
                PruneChangedRows(sources);
                _discoveryError = "";
            }
            error = "";
            return sources;
        }

        public void ResetSchedule()
        {
            int minutes = Math.Max(1, Math.Min(1440, Settings.QuotaRefreshMinutes));
            lock (_gate) if (!_disposed) _nextRefreshUtc = DateTime.UtcNow.AddMinutes(minutes);
        }

        public void MaybeRefresh()
        {
            lock (_gate) if (_disposed || DateTime.UtcNow < _nextRefreshUtc) return;
            Refresh();
        }

        public void Refresh()
        {
            CancellationTokenSource operation;
            lock (_gate)
            {
                if (_disposed || _active != null) return;
                operation = _active = new CancellationTokenSource();
                int minutes = Math.Max(1, Math.Min(1440, Settings.QuotaRefreshMinutes));
                _nextRefreshUtc = DateTime.UtcNow.AddMinutes(minutes);
            }
            RaiseChanged();
            ThreadPool.QueueUserWorkItem(delegate { RefreshWorker(operation); });
        }

        // 用户改变展示选择时作废旧操作，但仍等旧网络请求退出后再启动新操作，保证同实例不并发重入。
        internal void RestartRefresh()
        {
            bool refreshNow;
            lock (_gate)
            {
                if (_disposed) return;
                refreshNow = _active == null;
                InvalidateCore(!refreshNow);
            }
            RaiseChanged();
            if (refreshNow) Refresh();
        }

        internal void Invalidate()
        {
            lock (_gate)
            {
                if (_disposed) return;
                InvalidateCore(false);
            }
            RaiseChanged();
        }

        // 调用方持有 _gate。由拥有令牌的工作线程清理 _active，避免新旧批次重叠。
        private void InvalidateCore(bool restart)
        {
            if (_active != null) _active.Cancel();
            _restartPending = restart && _active != null;
            _rows = new QuotaSourceResult[0];
            _lastSuccessUtc = DateTime.MinValue;
            _nextRefreshUtc = restart ? DateTime.UtcNow : DateTime.MinValue;
        }

        private void RefreshWorker(CancellationTokenSource operation)
        {
            try { RefreshWorkerCore(operation); }
            finally
            {
                bool restart, notify;
                lock (_gate)
                {
                    _active = null;
                    restart = !_disposed && _restartPending;
                    notify = !_disposed && !restart;
                    _restartPending = false;
                }
                operation.Dispose();
                if (restart) Refresh();
                else if (notify) RaiseChanged();
            }
        }

        private void RefreshWorkerCore(CancellationTokenSource operation)
        {
            QuotaSourceResult[] previous;
            lock (_gate)
            {
                if (!IsCurrentOperation(operation)) return;
                previous = (QuotaSourceResult[])_rows.Clone();
            }
            QuotaSourceInfo[] available;
            try { available = _source.GetSources(); }
            catch (Exception ex)
            {
                FinishDiscoveryFailure(operation, SafeError(ex));
                return;
            }

            QuotaSourceInfo[] selected = SelectSources(available);
            bool anySuccess;
            QuotaSourceResult[] result = QueryAll(_source, selected, previous, out anySuccess, operation.Token);
            if (operation.IsCancellationRequested) return;

            // 网络期间 CC Switch 配置或用户选择可能变化。再次发现本地来源并比较查询版本；
            // 不一致时整批丢弃，旧配置的结果永远不能写回新实例生命周期。
            QuotaSourceInfo[] verified;
            try { verified = _source.GetSources(); }
            catch (Exception ex)
            {
                FinishDiscoveryFailure(operation, SafeError(ex));
                return;
            }
            QuotaSourceInfo[] verifiedSelected = SelectSources(verified);
            if (!SameQueryConfiguration(selected, verifiedSelected))
            {
                lock (_gate)
                {
                    if (!IsCurrentOperation(operation)) return;
                    _sources = verified;
                    PruneChangedRows(verified);
                    _nextRefreshUtc = DateTime.UtcNow;
                    _discoveryError = "订阅配置已变化，等待重新查询";
                }
                return;
            }

            lock (_gate)
            {
                if (!IsCurrentOperation(operation)) return;
                _sources = available;
                _rows = result;
                _discoveryError = "";
                if (anySuccess) _lastSuccessUtc = DateTime.UtcNow;
            }
        }

        private QuotaSourceInfo[] SelectSources(IList<QuotaSourceInfo> available)
        {
            return IsDemo ? new List<QuotaSourceInfo>(available).ToArray()
                : QuotaSourceSelection.Select(available, Settings.QuotaProviderInstanceIds, Settings.QuotaProviderSelectionSaved);
        }

        private void FinishDiscoveryFailure(CancellationTokenSource operation, string error)
        {
            lock (_gate)
            {
                if (!IsCurrentOperation(operation)) return;
                QuotaSourceResult[] stale = new QuotaSourceResult[_rows.Length];
                for (int i = 0; i < _rows.Length; i++) stale[i] = _rows[i].StaleCopy(error);
                _rows = stale;
                _discoveryError = error;
            }
        }

        private bool IsCurrentOperation(CancellationTokenSource operation)
        {
            return !_disposed && _active == operation && !operation.IsCancellationRequested;
        }

        private void PruneChangedRows(IList<QuotaSourceInfo> current)
        {
            List<QuotaSourceResult> kept = new List<QuotaSourceResult>();
            foreach (QuotaSourceResult row in _rows)
            {
                QuotaSourceInfo match = Find(current, row.SourceId);
                if (match != null && string.Equals(match.ConfigRevision, row.ConfigRevision, StringComparison.Ordinal)) kept.Add(row);
            }
            _rows = kept.ToArray();
        }

        private static bool SameQueryConfiguration(IList<QuotaSourceInfo> a, IList<QuotaSourceInfo> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!string.Equals(a[i].Id, b[i].Id, StringComparison.Ordinal)
                    || !string.Equals(a[i].ConfigRevision, b[i].ConfigRevision, StringComparison.Ordinal)) return false;
            return true;
        }

        internal static QuotaSourceResult[] QueryAll(IQuotaDataSource source,
            IList<QuotaSourceInfo> selected, IList<QuotaSourceResult> previous)
        {
            bool ignored;
            return QueryAll(source, selected, previous, out ignored);
        }

        internal static QuotaSourceResult[] QueryAll(IQuotaDataSource source,
            IList<QuotaSourceInfo> selected, IList<QuotaSourceResult> previous, out bool anySuccess,
            CancellationToken cancellation = default(CancellationToken))
        {
            List<QuotaSourceResult> rows = new List<QuotaSourceResult>();
            anySuccess = false;
            foreach (QuotaSourceInfo info in selected)
            {
                if (cancellation.IsCancellationRequested) break;
                try
                {
                    QuotaSnapshot[] items = QuotaQuery.Run(source, info, DateTime.UtcNow, cancellation);
                    if (items == null || items.Length == 0) throw new QuotaQueryException("接口未返回可展示的额度");
                    foreach (QuotaSnapshot item in items)
                        if (item == null || !string.Equals(item.ProviderInstanceId, info.ProviderInstanceId, StringComparison.Ordinal))
                            throw new QuotaQueryException("额度结果的订阅实例标识不一致");
                    rows.Add(new QuotaSourceResult(info, items, ""));
                    anySuccess = true;
                }
                catch (Exception ex)
                {
                    if (cancellation.IsCancellationRequested) break;
                    QuotaSourceResult old = Find(previous, info);
                    if (old != null && old.Items.Length > 0)
                    {
                        rows.Add(old.StaleCopy(SafeError(ex)));
                    }
                    else rows.Add(new QuotaSourceResult(info, new QuotaSnapshot[0], SafeError(ex)));
                }
            }
            return rows.ToArray();
        }

        private static QuotaSourceResult Find(IList<QuotaSourceResult> rows, QuotaSourceInfo info)
        {
            if (rows != null)
                foreach (QuotaSourceResult row in rows)
                    if (row != null && string.Equals(row.SourceId, info.Id, StringComparison.Ordinal)
                        && string.Equals(row.ConfigRevision, info.ConfigRevision, StringComparison.Ordinal)) return row;
            return null;
        }

        private static QuotaSourceInfo Find(IList<QuotaSourceInfo> rows, string id)
        {
            if (rows != null)
                foreach (QuotaSourceInfo row in rows)
                    if (row != null && string.Equals(row.Id, id, StringComparison.Ordinal)) return row;
            return null;
        }

        internal static string SafeError(Exception ex)
        {
            QuotaQueryException safe = ex as QuotaQueryException;
            return safe == null ? "查询失败，请稍后重试" : safe.Message;
        }

        private void RaiseChanged()
        {
            EventHandler handler = Changed;
            if (handler == null) return;
            foreach (EventHandler subscriber in handler.GetInvocationList())
            {
                try { subscriber(this, EventArgs.Empty); }
                catch { /* 单个 UI 订阅者退出或异常不能阻断其他通知与后台状态清理。 */ }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                if (_active != null) _active.Cancel();
                _restartPending = false;
                _rows = new QuotaSourceResult[0];
                _sources = new QuotaSourceInfo[0];
                _lastSuccessUtc = DateTime.MinValue;
            }
            Changed = null;
        }
    }
}
