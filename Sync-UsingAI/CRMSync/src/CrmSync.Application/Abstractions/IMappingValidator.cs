using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;
using CrmSync.Domain.Schema;

namespace CrmSync.Application.Abstractions;

/// <summary>
/// Deterministic checks that run after the LLM and before a mapping is saved or approved.
/// Pure logic: the caller reads both schemas (ISchemaReader) and passes them in.
/// Source is the SQL Server table; target is the Salesforce object (push direction).
/// </summary>
public interface IMappingValidator
{
    ValidationResult Validate(MappingDraft draft, SchemaObject source, SchemaObject target);
}