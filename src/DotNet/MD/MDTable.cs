// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using dnlib.IO;

namespace dnlib.DotNet.MD {
	/// <summary>
	/// A MD table (eg. Method table)
	/// </summary>
	[DebuggerDisplay("DL:{dataReader.Length} R:{Rows} RS:{TableInfo.RowSize} C:{Count} {TableInfo.Name}")]
	public sealed class MDTable : IDisposable, IFileSection {
		DataReader dataReader;

		// Fix for VS2015 expression evaluator: "The debugger is unable to evaluate this expression"
		int Count => TableInfo.Columns.Length;

		/// <inheritdoc/>
		public FileOffset StartOffset => (FileOffset)dataReader.StartOffset;

		/// <inheritdoc/>
		public FileOffset EndOffset => (FileOffset)dataReader.EndOffset;

		/// <summary>
		/// Gets the table
		/// </summary>
		public Table Table { get; }

		/// <summary>
		/// Gets the name of this table
		/// </summary>
		public string Name => TableInfo.Name;

		/// <summary>
		/// Returns total number of rows
		/// </summary>
		public uint Rows { get; internal set; }

		/// <summary>
		/// Gets the total size in bytes of one row in this table
		/// </summary>
		public uint RowSize => (uint)TableInfo.RowSize;

		/// <summary>
		/// Returns all the columns
		/// </summary>
		public IList<ColumnInfo> Columns => TableInfo.Columns;

		/// <summary>
		/// Returns <c>true</c> if there are no valid rows
		/// </summary>
		public bool IsEmpty => Rows == 0;

		/// <summary>
		/// Returns info about this table
		/// </summary>
		public TableInfo TableInfo { get; private set; }

		internal DataReader DataReader {
			get => dataReader;
			set => dataReader = value;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="table">The table</param>
		/// <param name="numRows">Number of rows in this table</param>
		/// <param name="tableInfo">Info about this table</param>
		internal MDTable(Table table, uint numRows, TableInfo tableInfo) {
			Table = table;
			Rows = numRows;
			TableInfo = tableInfo;

			var columns = tableInfo.Columns;
			int length = columns.Length;
			if (length > 0) Column0 = columns[0];
			if (length > 1) Column1 = columns[1];
			if (length > 2) Column2 = columns[2];
			if (length > 3) Column3 = columns[3];
			if (length > 4) Column4 = columns[4];
			if (length > 5) Column5 = columns[5];
			if (length > 6) Column6 = columns[6];
			if (length > 7) Column7 = columns[7];
			if (length > 8) Column8 = columns[8];
		}

		// So we don't have to call IList<T> indexer. A column is null if the table doesn't have that many columns.
		internal readonly ColumnInfo Column0 = null!;
		internal readonly ColumnInfo Column1 = null!;
		internal readonly ColumnInfo Column2 = null!;
		internal readonly ColumnInfo Column3 = null!;
		internal readonly ColumnInfo Column4 = null!;
		internal readonly ColumnInfo Column5 = null!;
		internal readonly ColumnInfo Column6 = null!;
		internal readonly ColumnInfo Column7 = null!;
		internal readonly ColumnInfo Column8 = null!;

		/// <summary>
		/// Checks whether the row <paramref name="rid"/> exists
		/// </summary>
		/// <param name="rid">Row ID</param>
		public bool IsValidRID(uint rid) => rid != 0 && rid <= Rows;

		/// <summary>
		/// Checks whether the row <paramref name="rid"/> does not exist
		/// </summary>
		/// <param name="rid">Row ID</param>
		public bool IsInvalidRID(uint rid) => rid == 0 || rid > Rows;

		/// <inheritdoc/>
		public void Dispose() {
			Rows = 0;
			TableInfo = null!;
			dataReader = default;
		}
	}
}
