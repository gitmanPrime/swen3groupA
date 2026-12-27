namespace DMS.BLL.Exceptions;

public class SearchServiceException(string message, Exception innerException)
    : Exception(message, innerException);