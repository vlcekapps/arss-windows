namespace ARSS.Services;

// Data-item automation peers can be queried before a visual row exists.
public interface IAccessibleListItem
{
    string AccessibleName { get; }
}
