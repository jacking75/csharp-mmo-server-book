namespace SharedPersistence;

public enum DatabaseErrorKind
{
    DuplicateKey,
    ForeignKeyViolation,
    Busy,
    Deadlock,
    SerializationFailure,
    Other
}
