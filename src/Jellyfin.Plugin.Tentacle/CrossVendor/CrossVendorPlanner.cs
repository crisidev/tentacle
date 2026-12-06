using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tentacle.Broker;
using Tentacle.Protocol;

namespace Jellyfin.Plugin.Tentacle.CrossVendor;

/// <summary>
/// Decides, for each transcode Jellyfin is about to start, whether it should run on
/// a tentacle with another vendor's GPU, and if so rebuilds it for that GPU
/// (<see cref="CommandRebuilder"/>). In shadow mode it only records what it would
/// have done. Every doubt leaves the job as Jellyfin built it.
/// </summary>
public sealed partial class CrossVendorPlanner
{
    private readonly TentacleRuntime _runtime;
    private readonly IServiceProvider _services;
    private readonly IConfigurationManager _configurationManager;
    private readonly ILogger<CrossVendorPlanner> _logger;
    private readonly ConcurrentDictionary<string, EncodingHelper> _helpers = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="CrossVendorPlanner"/> class.
    /// </summary>
    /// <param name="runtime">The broker's runtime.</param>
    /// <param name="services">Jellyfin's services (its EncodingHelper and what one needs).</param>
    /// <param name="configurationManager">Jellyfin's configuration.</param>
    /// <param name="logger">The logger.</param>
    public CrossVendorPlanner(TentacleRuntime runtime, IServiceProvider services, IConfigurationManager configurationManager, ILogger<CrossVendorPlanner> logger)
    {
        _runtime = runtime;
        _services = services;
        _configurationManager = configurationManager;
        _logger = logger;
    }

    /// <summary>
    /// The arguments to start a transcode with: rebuilt for a tentacle's GPU, or null
    /// to start it as Jellyfin built it.
    /// </summary>
    /// <param name="state">The job's state.</param>
    /// <param name="outputPath">Its output (the playlist, or the file).</param>
    /// <param name="original">The arguments Jellyfin built.</param>
    /// <param name="type">The job's type.</param>
    /// <returns>The rebuilt arguments, or null.</returns>
    public string? Plan(StreamState state, string outputPath, string original, TranscodingJobType type)
    {
        ArgumentNullException.ThrowIfNull(state);
        var broker = _runtime.Broker;
        if (broker.CrossVendorMode == PlacementMode.Disabled || type is not (TranscodingJobType.Hls or TranscodingJobType.Progressive) || state.VideoStream is null)
        {
            return null;
        }

        var analysis = ArgvAnalysis.Analyze("ffmpeg", ProcessArguments.Split(original), "/");
        var codec = state.ActualOutputVideoCodec;
        var stream = state.VideoStream;
        var hdr = stream.VideoRange != VideoRange.SDR;

        // HDR only goes to a GPU that tone-maps it as the server does.
        var node = broker.PlanCrossVendor(analysis, n => n.Gpu is { } gpu && WorkerEncodingOptions.TypeOf(gpu) is not null && WorkerEncodingOptions.CanEncode(gpu, codec) && WorkerEncodingOptions.RangeFits(stream, gpu));
        if (node?.Gpu is not { } target)
        {
            return null;
        }

        var serverOptions = _configurationManager.GetEncodingOptions();
        RebuildResult result;
        try
        {
            var workerOptions = WorkerEncodingOptions.For(serverOptions, target, tonemap: hdr)!;
            result = CommandRebuilder.Rebuild(_services.GetRequiredService<EncodingHelper>(), serverOptions, HelperFor(target, hdr), workerOptions, state, original, type, hdr: WorkerEncodingOptions.RangeFits(stream, target));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Jellyfin's helpers on another GPU's settings: any surprise leaves the job alone.
            LogFailed(e, node.Name);
            broker.Metrics.CrossVendor(node.Name, "skipped:error", "Transcode");
            return null;
        }

        var changed = result.Arguments is { } args ? CommandRebuilder.WhatChanged(ProcessArguments.Split(original), ProcessArguments.Split(args)) : null;
        if (result.Arguments is not { } rebuilt || changed is not null || !IsFor(rebuilt, target))
        {
            var outcome = !result.Rebuilt ? result.Outcome : changed is not null ? "skipped:changed:" + changed : "skipped:vendor";
            LogSkipped(node.Name, outcome);
            broker.Metrics.CrossVendor(node.Name, Label(outcome), "Transcode");
            return null;
        }

        // Shadow: its own setting, or where jobs run overall (it never goes further).
        var shadow = broker.CrossVendorMode != PlacementMode.Active;
        broker.NoteCrossVendor(outputPath, node, "ffmpeg " + original, "ffmpeg " + rebuilt, ProcessArguments.Split(rebuilt), shadow);
        LogRebuilt(node.Name, Scheduler.CrossVendorReason(target), shadow ? "would run there (shadow mode)" : "runs there");
        return shadow ? null : rebuilt;
    }

    /// <summary>
    /// Plans one trickplay extraction Jellyfin is about to start: if a tentacle with another
    /// vendor's GPU should take it, predicts the command lines Jellyfin will start (built the
    /// way its media encoder builds them, <see cref="TrickplayCommand"/>) and rebuilds each for
    /// that GPU; the broker runs the rebuild when the shim brings exactly the prediction.
    /// Never throws: any doubt leaves the job as Jellyfin builds it.
    /// </summary>
    /// <param name="request">What Jellyfin was asked to extract.</param>
    /// <param name="serverHelper">The EncodingHelper Jellyfin builds it with.</param>
    /// <param name="encoderVersion">Jellyfin's ffmpeg version.</param>
    public void PlanTrickplay(TrickplayRequest request, EncodingHelper serverHelper, Version encoderVersion)
    {
        ArgumentNullException.ThrowIfNull(request);
        var broker = _runtime.Broker;
        if (broker.CrossVendorMode == PlacementMode.Disabled)
        {
            return;
        }

        TentacleNode? node = null;
        try
        {
            var serverOptions = _configurationManager.GetEncodingOptions();
            var temp = _configurationManager.CommonApplicationPaths.TempDirectory;
            var threads = EncodingHelper.GetNumberOfThreads(null, serverOptions, null);
            var server = TrickplayCommand.Build(serverHelper, serverOptions, encoderVersion, threads, temp, request);
            if (server.Count == 0)
            {
                return;
            }

            // HDR only goes to a GPU that tone-maps it as the server does.
            var analysis = ArgvAnalysis.Analyze("ffmpeg", ProcessArguments.Split(server[0]), "/");
            node = broker.PlanCrossVendor(analysis, n => n.Gpu is { } gpu && WorkerEncodingOptions.TypeOf(gpu) is not null && TrickplayCommand.WhyNotRebuilt(request, gpu) is null);
            if (node?.Gpu is not { } target)
            {
                return;
            }

            if (TrickplayCommand.WhyNotRebuilt(request, target) is { } why)
            {
                LogTrickplaySkipped(node.Name, "skipped:" + why);
                broker.Metrics.CrossVendor(node.Name, "skipped:" + why, "Trickplay");
                return;
            }

            var hdr = TrickplayCommand.IsHdr(request);
            var workerOptions = WorkerEncodingOptions.For(serverOptions, target, tonemap: hdr)!;
            var worker = TrickplayCommand.Build(HelperFor(target, hdr), workerOptions, encoderVersion, threads, temp, request);
            var outcome = worker.Count == server.Count ? null : "skipped:shape";
            var attempts = new List<TrickplayAttempt>(server.Count);
            for (var i = 0; outcome is null && i < server.Count; i++)
            {
                var rebuilt = CommandRebuilder.PinVaapiDevice(worker[i], workerOptions);
                var serverArgv = ProcessArguments.Split(server[i]);
                var rebuiltArgv = ProcessArguments.Split(rebuilt);
                if (CommandRebuilder.WhatChanged(serverArgv, rebuiltArgv) is { } changed)
                {
                    outcome = "skipped:changed:" + changed;
                }
                else if (!IsFor(rebuilt, target))
                {
                    outcome = "skipped:vendor";
                }

                attempts.Add(new TrickplayAttempt(serverArgv, rebuiltArgv));
            }

            if (outcome is not null)
            {
                LogTrickplaySkipped(node.Name, outcome);
                broker.Metrics.CrossVendor(node.Name, Label(outcome), "Trickplay");
                return;
            }

            var shadow = broker.CrossVendorMode != PlacementMode.Active;
            broker.NoteTrickplay(node, attempts, temp, shadow);
            LogTrickplayPlanned(node.Name, Scheduler.CrossVendorReason(target), shadow ? "would run there (shadow mode)" : "runs there");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogTrickplayFailed(e, node?.Name ?? "-");
            if (node is not null)
            {
                broker.Metrics.CrossVendor(node.Name, "skipped:error", "Trickplay");
            }
        }
    }

    /// <summary>
    /// Whether a rebuilt command line is for a tentacle's GPU: it names that GPU's vendor,
    /// or (plain VAAPI, which names none) drives only that GPU's hardware API. Anything
    /// still naming the server's hardware (h264_qsv, driver=iHD) is not.
    /// </summary>
    /// <param name="rebuilt">The rebuilt arguments.</param>
    /// <param name="gpu">The tentacle's GPU.</param>
    /// <returns>True if it is.</returns>
    public static bool IsFor(string rebuilt, GpuInfo gpu)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        var analysis = ArgvAnalysis.Analyze("ffmpeg", ProcessArguments.Split(rebuilt), "/");
        return analysis.UsesHardware && (analysis.HardwareVendor is { } vendor
            ? string.Equals(vendor, gpu.Vendor, StringComparison.Ordinal)
            : string.Equals(analysis.HardwareApi, gpu.Api, StringComparison.Ordinal));
    }

    // Metric labels: the reason, without the part name after a second colon.
    private static string Label(string outcome)
    {
        var second = outcome.IndexOf(':', outcome.IndexOf(':', StringComparison.Ordinal) + 1);
        return second < 0 ? outcome : outcome[..second];
    }

    // One helper per GPU, and per whether it builds an HDR job to tone-map there (Vulkan).
    private EncodingHelper HelperFor(GpuInfo gpu, bool tonemap)
    {
        var vulkan = tonemap && WorkerEncodingOptions.CanTonemap(gpu);
        return _helpers.GetOrAdd($"{gpu.Vendor}|{gpu.Api}|{gpu.Device}|{(vulkan ? "vulkan" : "plain")}", _ =>
            ActivatorUtilities.CreateInstance<EncodingHelper>(_services, new WorkerMediaEncoder(_services.GetRequiredService<IMediaEncoder>(), gpu, vulkan)));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Tentacle: transcode rebuilt for {Node} ({Reason}): {What}")]
    private partial void LogRebuilt(string node, string reason, string what);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Tentacle: transcode not rebuilt for {Node}: {Outcome}")]
    private partial void LogSkipped(string node, string outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tentacle: rebuilding a transcode for {Node} failed; it runs as Jellyfin built it")]
    private partial void LogFailed(Exception e, string node);

    [LoggerMessage(Level = LogLevel.Information, Message = "Tentacle: trickplay job rebuilt for {Node} ({Reason}): {What}")]
    private partial void LogTrickplayPlanned(string node, string reason, string what);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Tentacle: trickplay job not rebuilt for {Node}: {Outcome}")]
    private partial void LogTrickplaySkipped(string node, string outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tentacle: planning a trickplay job for {Node} failed; it runs as Jellyfin builds it")]
    private partial void LogTrickplayFailed(Exception e, string node);
}
