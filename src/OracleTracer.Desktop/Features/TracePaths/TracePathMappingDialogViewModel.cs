using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using OracleTracer.Features.Shared;
using OracleTracer.Paths;

namespace OracleTracer.Features.TracePaths;

public enum TracePathMappingField
{
    ServerDirectory = 0,
    TargetDirectory = 1
}

public sealed class TracePathMappingDialogViewModel : ObservableObject
{
    private TracePathMapping? _selectedMapping;
    private string? _validationError;

    public TracePathMappingDialogViewModel(IEnumerable<TracePathMapping>? currentMappings)
    {
        Mappings = new ObservableCollection<TracePathMapping>();
        if (currentMappings is not null)
        {
            foreach (TracePathMapping mapping in currentMappings)
            {
                if (mapping is not null)
                {
                    Mappings.Add(mapping);
                }
            }
        }

        ResultMappings = new ReadOnlyCollection<TracePathMapping>(new List<TracePathMapping>(Mappings));
    }

    public ObservableCollection<TracePathMapping> Mappings { get; }

    public TracePathMapping? SelectedMapping
    {
        get => _selectedMapping;
        set
        {
            if (SetProperty(ref _selectedMapping, value))
            {
                OnPropertyChanged(nameof(CanRemoveSelectedMapping));
            }
        }
    }

    public bool CanRemoveSelectedMapping => SelectedMapping is not null;
    public int MappingCount => Mappings.Count;
    public bool HasMappings => Mappings.Count > 0;

    public string? ValidationError
    {
        get => _validationError;
        private set => SetProperty(ref _validationError, value);
    }

    public IReadOnlyList<TracePathMapping> ResultMappings { get; private set; }
    public TracePathAccessPolicy ResultPolicy => TracePathAccessPolicy.ForPathMapping(ResultMappings);

    public void ClearValidationError() => ValidationError = null;

    public bool TryAddMapping(
        string? serverDirectory,
        string? targetDirectory,
        out TracePathMappingField focusField)
    {
        focusField = TracePathMappingField.ServerDirectory;
        if (!TracePathMapping.TryCreate(
                serverDirectory,
                targetDirectory,
                out TracePathMapping? mapping,
                out string? error,
                out bool invalidServerField))
        {
            focusField = invalidServerField
                ? TracePathMappingField.ServerDirectory
                : TracePathMappingField.TargetDirectory;
            ValidationError = error ?? "Enter valid server and target directory paths.";
            return false;
        }

        for (int i = 0; i < Mappings.Count; i++)
        {
            TracePathMapping existing = Mappings[i];
            if (existing.HasSameServerDirectory(mapping))
            {
                focusField = TracePathMappingField.ServerDirectory;
                ValidationError = existing.HasSameTargetDirectory(mapping)
                    ? "This directory mapping already exists."
                    : "A mapping for this server directory already exists with a different target. Remove the existing mapping first.";
                return false;
            }
        }

        Mappings.Add(mapping!);
        SelectedMapping = mapping;
        ValidationError = null;
        OnPropertyChanged(nameof(MappingCount));
        OnPropertyChanged(nameof(HasMappings));
        return true;
    }

    public bool RemoveSelectedMapping()
    {
        if (SelectedMapping is null)
        {
            return false;
        }

        Mappings.Remove(SelectedMapping);
        SelectedMapping = null;
        ValidationError = null;
        OnPropertyChanged(nameof(MappingCount));
        OnPropertyChanged(nameof(HasMappings));
        return true;
    }

    public bool TrySave(
        string? pendingServerDirectory,
        string? pendingTargetDirectory,
        out TracePathMappingField focusField)
    {
        focusField = TracePathMappingField.ServerDirectory;
        bool hasPendingServer = !string.IsNullOrWhiteSpace(pendingServerDirectory);
        bool hasPendingTarget = !string.IsNullOrWhiteSpace(pendingTargetDirectory);

        if (hasPendingServer || hasPendingTarget)
        {
            focusField = hasPendingServer && !hasPendingTarget
                ? TracePathMappingField.TargetDirectory
                : TracePathMappingField.ServerDirectory;
            ValidationError = "Click Add mapping to include the pending directory entry, or clear the input fields before saving.";
            return false;
        }

        ResultMappings = new ReadOnlyCollection<TracePathMapping>(new List<TracePathMapping>(Mappings));
        ValidationError = null;
        return true;
    }
}
