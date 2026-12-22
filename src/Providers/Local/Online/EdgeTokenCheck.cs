namespace Netor.Saynextor.Providers.Local.Online;

// 已验证的 Sec-MS-GEC v2 样本：算法被改动时立即暴露，不联网。
internal static class EdgeTokenCheck
{
    private static readonly (long Unix, string Expected)[] Cases =
    [
        (1735689600, "54404AFE67C9B44A-E72E51D8B4F5F75E9A96B7E20D7877227455BC310433BD30C817CD54A1D9313E"),
        (1760000000, "6D50DDDB91812C33-DD68EFB01898B0750C9797D51A5FF93471DFDAE6888A1039D532CBDCCE54545D"),
        (1700000000, "2CD23A2CA0B2595A-F3C846C370E05F9CC83ACC5F995C5F5D87A4D0F14CE8936A0F902E64099E38A2"),
    ];

    public static bool Verify()
    {
        foreach (var (unix, expected) in Cases)
        {
            string actual = EdgeDrm.GenerateSecMsGec(DateTimeOffset.FromUnixTimeSeconds(unix));
            if (!string.Equals(actual, expected, StringComparison.Ordinal)) return false;
        }
        return true;
    }
}
