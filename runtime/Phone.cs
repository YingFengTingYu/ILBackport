#if WP7
namespace System.IO
{
    public class InvalidDataException : Exception
    {
        public InvalidDataException() { }
        public InvalidDataException(string message) : base(message) { }
        public InvalidDataException(string message, Exception cause) : base(message, cause) { }
    }
}
#endif
