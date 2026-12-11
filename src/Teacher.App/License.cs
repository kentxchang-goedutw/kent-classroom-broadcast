namespace ClassroomBroadcast.Teacher;

/// <summary>授權說明（規劃書 9.3 節）。</summary>
public static class License
{
    public const string Summary =
@"本程式採用 PolyForm Noncommercial 1.0.0 非商業授權條款。
Required Notice: Copyright © 2026 阿剛老師（https://kentxchang.blogspot.tw）

您可以自由：
・使用：個人、學校、政府機關、公益團體等非營利單位皆可免費使用。
・複製與分享：複製本程式並分享給他人。
・修改：修改本程式的原始碼，並分享修改後的版本。

但需遵守以下條件：
・不得商業使用：不得販售本程式或其修改版本，也不得用於營利目的（例如營利公司、補習班的營業用途）。
・保留版權聲明：分享本程式或修改版本時，必須保留上方的版權聲明（Required Notice）與本授權條款。

免責聲明：
・本程式「依現狀」提供，不提供任何保證；作者不對使用本程式造成的任何損失負責。

條款全文：https://polyformproject.org/licenses/noncommercial/1.0.0/";

    public static string FullText
    {
        get
        {
            using var s = typeof(License).Assembly.GetManifestResourceStream("LICENSE");
            return s == null ? "https://polyformproject.org/licenses/noncommercial/1.0.0/" : new StreamReader(s).ReadToEnd();
        }
    }
}
