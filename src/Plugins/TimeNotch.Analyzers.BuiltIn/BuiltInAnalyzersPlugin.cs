// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Analyzers.BuiltIn.Analyzers;
using TimeNotch.Analyzers.BuiltIn.Community;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Analyzers.BuiltIn.Seeds;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;

namespace TimeNotch.Analyzers.BuiltIn;

public sealed class BuiltInAnalyzersPlugin(
    FFmpegMediaProbeService ffmpeg,
    IDataStoreProvider? dataStore = null,
    Func<HttpClient>? httpClientFactory = null) : ITimeNotchPlugin
{
    public BuiltInAnalyzersPlugin()
        : this(new FFmpegMediaProbeService(), null, () => new HttpClient())
    {
    }

    public PluginManifest Manifest { get; } = new()
    {
        Id = "analyzers.builtin",
        Name = "Built-in Multi-Modal Analyzers, Community Sources & EDL Importer",
        Version = "1.0.0",
        Axes =
        [
            PluginExtensionAxis.SegmentAnalyzer,
            PluginExtensionAxis.CommunitySource,
            PluginExtensionAxis.SeedImporter
        ],
        Description = "Provides Embedded Chapter, Chromaprint Audio Fingerprint, Keyframe Visual/Card Credits, CJK Subtitle, Anime Preview Deriver, IntroDB/TheIntroDB/AniSkip+ARM community lookups, and inverse-offset .edl seed importer."
    };

    public void Register(IPluginRegistrar registrar)
    {
        var factory = httpClientFactory ?? (() => new HttpClient());

        registrar.RegisterSegmentAnalyzer(new EmbeddedChapterAnalyzer(ffmpeg, dataStore));
        registrar.RegisterSegmentAnalyzer(new ChromaprintSeasonAnalyzer(ffmpeg, dataStore));
        registrar.RegisterSegmentAnalyzer(new KeyframeCreditsAnalyzer(ffmpeg));
        registrar.RegisterSegmentAnalyzer(new SubtitleCueAnalyzer(ffmpeg));
        registrar.RegisterSegmentAnalyzer(new AnimePreviewDeriverAnalyzer());

        registrar.RegisterCommunitySource(new IntroDbCommunitySource(factory));
        registrar.RegisterCommunitySource(new TheIntroDbCommunitySource(factory));
        registrar.RegisterCommunitySource(new AniSkipCommunitySource(factory));

        registrar.RegisterSeedImporter(new EdlSeedImporter(ffmpeg, dataStore));
    }
}
