// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Controls.DragDrop;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;

namespace Files.Platform.Tests.DragDrop
{
	[TestClass]
	public sealed class FileDragActionsTests
	{
		private const DataPackageOperation CopyOrMove = DataPackageOperation.Copy | DataPackageOperation.Move;

		[TestMethod]
		[DataRow(false, false, false, true, DataPackageOperation.Move | DataPackageOperation.Copy)]
		[DataRow(false, false, false, false, DataPackageOperation.Copy)]
		[DataRow(true, false, false, true, DataPackageOperation.Copy)]
		[DataRow(false, true, false, false, DataPackageOperation.Move | DataPackageOperation.Copy)]
		[DataRow(true, true, false, true, DataPackageOperation.Link)]
		[DataRow(false, false, true, true, DataPackageOperation.Link)]
		public void DragOfThisWindow_UsesHeldKeys(bool control, bool shift, bool alt, bool sameDrive, DataPackageOperation expected)
		{
			// A drag started in the window reaches the drop target without modifiers; the held keys stand in for them
			var modifiers = FileDragActions.ModifiersFromKeys(control, shift, alt);
			Assert.AreEqual(expected, FileDragActions.ChooseFolderOperation(DataPackageOperation.None, DataPackageOperation.Copy, modifiers,
				isInternal: true, defaultToMove: sameDrive, copyFromArchive: false));
		}

		[TestMethod]
		[DataRow(DataPackageOperation.Copy, CopyOrMove, true, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.Move, CopyOrMove, false, DataPackageOperation.Move)]
		[DataRow(DataPackageOperation.Link, CopyOrMove | DataPackageOperation.Link, true, DataPackageOperation.Link)]
		[DataRow(DataPackageOperation.None, DataPackageOperation.Copy, true, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.None, DataPackageOperation.Move, false, DataPackageOperation.Move)]
		[DataRow(DataPackageOperation.None, DataPackageOperation.Link, true, DataPackageOperation.Link)]
		[DataRow(DataPackageOperation.None, CopyOrMove, true, DataPackageOperation.Move)]
		[DataRow(DataPackageOperation.None, CopyOrMove, false, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.None, CopyOrMove | DataPackageOperation.Link, true, DataPackageOperation.Move)]
		[DataRow(DataPackageOperation.None, CopyOrMove | DataPackageOperation.Link, false, DataPackageOperation.Copy)]
		[DataRow(CopyOrMove, CopyOrMove, true, DataPackageOperation.Move)]
		[DataRow(CopyOrMove, CopyOrMove, false, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.Move, DataPackageOperation.Copy, true, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.None, DataPackageOperation.None, true, DataPackageOperation.None)]
		public void ExternalDrag_UsesSourceAction(DataPackageOperation requested, DataPackageOperation allowed,
			bool sameDrive, DataPackageOperation expected)
		{
			Assert.AreEqual(expected, FileDragActions.ChooseFolderOperation(requested, allowed, DragDropModifiers.None,
				isInternal: false, defaultToMove: sameDrive, copyFromArchive: false));
		}

		[TestMethod]
		[DataRow(DataPackageOperation.None, DataPackageOperation.Link, true, DataPackageOperation.Link)]
		[DataRow(DataPackageOperation.None, DataPackageOperation.Link, false, DataPackageOperation.None)]
		[DataRow(DataPackageOperation.Link, DataPackageOperation.Link, false, DataPackageOperation.None)]
		[DataRow(DataPackageOperation.None, CopyOrMove, true, DataPackageOperation.Move)]
		public void ExternalDrag_RespectsDestinationLinkSupport(DataPackageOperation requested, DataPackageOperation allowed,
			bool supportsLink, DataPackageOperation expected)
		{
			Assert.AreEqual(expected, FileDragActions.ChooseFolderOperation(requested, allowed, DragDropModifiers.None,
				isInternal: false, defaultToMove: true, copyFromArchive: false, supportsLink: supportsLink));
		}

		[TestMethod]
		[DataRow(DataPackageOperation.None, CopyOrMove, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.Move, CopyOrMove, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.None, DataPackageOperation.Move, DataPackageOperation.None)]
		public void ExternalDrag_ArchiveDefaultsToCopyWhenAllowed(DataPackageOperation requested, DataPackageOperation allowed,
			DataPackageOperation expected)
		{
			Assert.AreEqual(expected, FileDragActions.ChooseFolderOperation(requested, allowed, DragDropModifiers.None,
				isInternal: false, defaultToMove: true, copyFromArchive: true));
		}

		[TestMethod]
		[DataRow(DataPackageOperation.Move, CopyOrMove, DragDropModifiers.Control, true, DataPackageOperation.Copy)]
		[DataRow(DataPackageOperation.Copy, CopyOrMove, DragDropModifiers.Shift, true, DataPackageOperation.Move)]
		[DataRow(DataPackageOperation.Copy, CopyOrMove | DataPackageOperation.Link, DragDropModifiers.Alt, true, DataPackageOperation.Link)]
		[DataRow(DataPackageOperation.Copy, CopyOrMove | DataPackageOperation.Link, DragDropModifiers.Alt, false, DataPackageOperation.None)]
		[DataRow(DataPackageOperation.Copy, DataPackageOperation.Copy, DragDropModifiers.Shift, true, DataPackageOperation.None)]
		[DataRow(DataPackageOperation.Move, DataPackageOperation.Move, DragDropModifiers.Control, true, DataPackageOperation.None)]
		public void ExternalDrag_ModifiersRequireAnOfferedAndSupportedAction(DataPackageOperation requested, DataPackageOperation allowed,
			DragDropModifiers modifiers, bool supportsLink, DataPackageOperation expected)
		{
			Assert.AreEqual(expected, FileDragActions.ChooseFolderOperation(requested, allowed, modifiers,
				isInternal: false, defaultToMove: true, copyFromArchive: false, supportsLink: supportsLink));
		}

		[TestMethod]
		[DataRow(true, false, DragDropModifiers.None, CopyOrMove)]
		[DataRow(false, false, DragDropModifiers.None, DataPackageOperation.Copy)]
		[DataRow(true, true, DragDropModifiers.None, DataPackageOperation.Copy)]
		[DataRow(true, false, DragDropModifiers.Control, DataPackageOperation.Copy)]
		[DataRow(false, false, DragDropModifiers.Shift, CopyOrMove)]
		[DataRow(true, false, DragDropModifiers.Control | DragDropModifiers.Shift, DataPackageOperation.Link)]
		[DataRow(true, false, DragDropModifiers.Alt, DataPackageOperation.Link)]
		public void InternalDrag_PreservesDefaultsAndModifierOverrides(bool sameDrive, bool archive,
			DragDropModifiers modifiers, DataPackageOperation expected)
		{
			Assert.AreEqual(expected, FileDragActions.ChooseFolderOperation(DataPackageOperation.None, CopyOrMove, modifiers,
				isInternal: true, defaultToMove: sameDrive, copyFromArchive: archive));
		}
	}
}
