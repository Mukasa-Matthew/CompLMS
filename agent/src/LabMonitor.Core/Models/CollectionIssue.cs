namespace LabMonitor.Core.Models;

/// <summary>A non-fatal problem during collection, reported instead of crashing or inventing data.</summary>
public sealed record CollectionIssue(string Component, string Message);
