using Xunit;

// WPF is not safe to bring up from several threads at once. The first use of WPF types on one thread (Application.InitializeComponent
// on the shared UI thread, a FlowDocument on a private STA thread, a layout-audit window on another) takes the BAML schema-context
// lock and the static-constructor locks of ContentPresenter / ItemsControl in opposite orders, and the process deadlocks
// (reproduced with dotnet-stack: three threads stuck in WpfSharedBamlSchemaContext.GetKnownXamlType / ItemsControl..cctor, the render test
// "timed out after 180s" with 0 screens completed; see .chatgpt/enterprise-pos-final/evidence/fpg-cihang-notes.md).
// xunit runs test classes in parallel by default, so every class of this assembly runs one after the other.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
