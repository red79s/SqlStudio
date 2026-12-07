namespace Common.Model
{
    public class ColumnValueDescription
    {
        public string Source { get; set; }
        public string TableName { get; set; }
        public string ColumnName { get; set; }
        public string Value { get; set; }
        public string Description { get; set; }

        public override string ToString()
        {
            return $"{TableName} {ColumnName} {Value}";
        }
    }
}
