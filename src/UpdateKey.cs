namespace PcLink
{
    internal static partial class UpdateKey
    {
        internal static readonly string PublicXml;
        static partial void SetLocalKey(ref string value);

        static UpdateKey()
        {
            string value = "";
            SetLocalKey(ref value);
            PublicXml = value;
        }
    }
}
