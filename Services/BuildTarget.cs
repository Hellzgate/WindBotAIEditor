using System;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// R10 Phase 2: 코드젠/빌드 대상 런타임.
    /// <para><see cref="Legacy"/> = 기존 EDOPro 41.0.2 WindBot(ExecutorBase.dll, raw long desc) — 기본값(무회귀).</para>
    /// <para><see cref="Iceygo"/> = windbot-iceygo(WindBot.exe 직접 참조, int32 변환 desc) — 듀얼 타깃.</para>
    /// </summary>
    public enum BuildTarget
    {
        Legacy,
        Iceygo
    }

    /// <summary>
    /// R10 Phase 2: iceygo 런타임이 raw desc64 를 int32 로 변환하는 규칙의 단일 정본.
    /// <para>근거: windbot-iceygo <c>Game/GameBehavior.cs</c> ConvertDesc64 / NormalizeOptionDesc (Phase 0 실측).</para>
    /// <para>⚠ rules.json 원본은 raw64 를 그대로 유지한다 — 변환은 <c>--target iceygo</c> 코드젠 방출 시점에만 적용한다.</para>
    /// </summary>
    public static class IceygoDesc
    {
        /// <summary>
        /// iceygo <c>ConvertDesc64</c>: EDOPro core 11 의 (cardCode &lt;&lt; 20) | stringId → (cardCode * 16) | (stringId &amp; 0xf).
        /// code == 0 이면 sid 를 그대로 반환한다. raw &lt; 0 (센티널) 은 변환 금지.
        /// </summary>
        public static int ConvertDesc64(long raw)
        {
            if (raw < 0) throw new ArgumentOutOfRangeException("raw", "Sentinel desc (<0) must not be converted.");
            ulong u = (ulong)raw;
            ulong code = u >> 20;
            ulong sid = u & 0xffffful;
            if (code == 0) return (int)sid;
            return unchecked((int)(code * 16ul + (sid & 0xful)));
        }

        /// <summary>sid(하위 20비트) 가 16 이상이라 iceygo 변환 시 하위 4비트만 남아 정보가 손실되는가.</summary>
        public static bool HasSidTruncation(long raw)
        {
            if (raw < 0) return false;
            ulong u = (ulong)raw;
            return (u >> 20) != 0 && (u & 0xffffful) >= 16ul;
        }

        /// <summary>code * 16 + (sid &amp; 0xf) 가 int32 범위를 넘어 unchecked 캐스팅으로 음수가 되는가.</summary>
        public static bool HasInt32Overflow(long raw)
        {
            if (raw < 0) return false;
            ulong u = (ulong)raw;
            ulong code = u >> 20;
            if (code == 0) return false;
            return code * 16ul + ((u & 0xffffful) & 0xful) > (ulong)int.MaxValue;
        }

        /// <summary>
        /// iceygo <c>NormalizeOptionDesc</c> — OnSelectOption 전용(ActivateDescription/OnSelectYesNo/OnChaining 에 적용 금지).
        /// EDOPro system strings / per-card ToHandOrElse Stringids → YGOPro IDs.
        /// </summary>
        public static int NormalizeOptionDesc(int opt)
        {
            if (opt == 573) return 1190; // Add to hand
            if (opt == 574) return 1191; // Send to GY
            switch (opt)
            {
                case 87746184 * 16 + 3:  // Albion the Branded Dragon (Set)
                case 101403039 * 16 + 3: // Ashtrama Yoami (Set)
                case 17020474 * 16 + 3:  // Ashtraja Susanoo (Set)
                case 90829280 * 16 + 4:  // Spirit of Yubel (Set)
                    return 1153;
                case 72272462 * 16 + 3:  // Despian Quaeritis (SpSummon)
                case 1906812 * 16 + 3:   // Sprind the Irondash Dragon (SpSummon)
                case 41373230 * 16 + 3:  // Titaniklad the Ash Dragon (SpSummon)
                case 97556336 * 16 + 3:  // Medius the Pure / Elfnote (SpSummon)
                case 65961304 * 16 + 2:  // Kewl Tune B2B (SpSummon)
                case 3294539 * 16 + 3:   // Crimson Blade Dragon (SpSummon)
                    return 1152;
                default:
                    return opt;
            }
        }

        /// <summary>OnSelectOption 전용: NormalizeOptionDesc(ConvertDesc64(raw)).</summary>
        public static int ConvertOptionDesc64(long raw)
        {
            return NormalizeOptionDesc(ConvertDesc64(raw));
        }
    }
}
