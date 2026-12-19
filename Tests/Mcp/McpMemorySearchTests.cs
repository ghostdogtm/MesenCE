using Mesen.Mcp;
using Xunit;

namespace Mesen.Mcp.Tests;

public class McpMemorySearchTests
{
	[Theory]
	[InlineData(1, 4)]
	[InlineData(2, 3)]
	[InlineData(4, 1)]
	public void Start_EveryAddressWithRoomForTheValueIsACandidate(int size, int expected)
	{
		McpMemorySearch search = new(new byte[4], size, false);
		Assert.Equal(expected, search.Count);
	}

	[Fact]
	public void Start_InvalidSizeThrows()
	{
		Assert.Throws<McpToolException>(() => new McpMemorySearch(new byte[4], 3, false));
	}

	[Fact]
	public void Filter_EqKeepsAddressesWithThatValue()
	{
		McpMemorySearch search = new(new byte[] { 1, 2, 3, 2 }, 1, false);
		Assert.Equal(2, search.Filter(new byte[] { 1, 2, 3, 2 }, McpOp.Eq, 2));
		var results = search.Results(new byte[] { 1, 2, 3, 2 }, 10);
		Assert.Equal(new[] { 1, 3 }, results.ConvertAll(r => r.Address));
	}

	[Fact]
	public void Filter_ChainNarrowsDownLikeACheatFinder()
	{
		McpMemorySearch search = new(new byte[] { 5, 5, 5, 5 }, 1, false);
		Assert.Equal(2, search.Filter(new byte[] { 5, 6, 5, 4 }, McpOp.Changed, null));
		Assert.Equal(1, search.Filter(new byte[] { 5, 6, 5, 3 }, McpOp.Decreased, null));
		var results = search.Results(new byte[] { 5, 6, 5, 3 }, 10);
		Assert.Single(results);
		Assert.Equal((3, 3L, 3L), results[0]);
	}

	[Fact]
	public void Filter_UnchangedAfterChangedKeepsOnlyStableAddresses()
	{
		McpMemorySearch search = new(new byte[] { 1, 1, 1 }, 1, false);
		search.Filter(new byte[] { 2, 1, 2 }, McpOp.Changed, null);
		Assert.Equal(1, search.Filter(new byte[] { 2, 1, 3 }, McpOp.Unchanged, null));
	}

	[Fact]
	public void Filter_IncreasedByRequiresTheExactDifference()
	{
		McpMemorySearch search = new(new byte[] { 1, 1, 1 }, 1, false);
		Assert.Equal(1, search.Filter(new byte[] { 2, 3, 1 }, McpOp.Increased, null, 1));
	}

	[Fact]
	public void Filter_DecreasedByRequiresTheExactDifference()
	{
		McpMemorySearch search = new(new byte[] { 9, 9, 9 }, 1, false);
		Assert.Equal(1, search.Filter(new byte[] { 8, 7, 9 }, McpOp.Decreased, null, 2));
	}

	[Fact]
	public void Filter_TwoByteValuesAreLittleEndian()
	{
		McpMemorySearch search = new(new byte[] { 0, 0, 0, 0 }, 2, false);
		//Addresses 0 (0x0034), 1 (0x3400 | 0x12 -> bytes 34 12 = 0x1234 at address 1), 2 (0x0012)
		search.Filter(new byte[] { 0x00, 0x34, 0x12, 0x00 }, McpOp.Eq, 0x1234);
		var results = search.Results(new byte[] { 0x00, 0x34, 0x12, 0x00 }, 10);
		Assert.Single(results);
		Assert.Equal(1, results[0].Address);
	}

	[Fact]
	public void Filter_SignedValuesCompareAsNegativeNumbers()
	{
		McpMemorySearch search = new(new byte[] { 0, 0 }, 1, true);
		Assert.Equal(1, search.Filter(new byte[] { 0xFF, 0x01 }, McpOp.Lt, 0));
	}

	[Fact]
	public void Filter_NothingLeftIsNotAnError()
	{
		McpMemorySearch search = new(new byte[] { 1, 2 }, 1, false);
		Assert.Equal(0, search.Filter(new byte[] { 1, 2 }, McpOp.Eq, 99));
		Assert.Equal(0, search.Filter(new byte[] { 1, 2 }, McpOp.Changed, null));
		Assert.Empty(search.Results(new byte[] { 1, 2 }, 10));
	}

	[Fact]
	public void Filter_InvalidArgumentsThrow()
	{
		McpMemorySearch search = new(new byte[] { 1, 2 }, 1, false);
		Assert.Throws<McpToolException>(() => search.Filter(new byte[] { 1, 2 }, McpOp.Eq, null));
		Assert.Throws<McpToolException>(() => search.Filter(new byte[] { 1, 2 }, McpOp.Eq, 1, 1));
		Assert.Throws<McpToolException>(() => search.Filter(new byte[] { 1, 2, 3 }, McpOp.Changed, null));
		Assert.Equal(2, search.Count); //failed filters leave the search alone
	}

	[Fact]
	public void Results_ShowSnapshotAndLiveValuesAndHonourTheLimit()
	{
		McpMemorySearch search = new(new byte[] { 1, 2, 3, 4 }, 1, false);
		var results = search.Results(new byte[] { 9, 9, 9, 9 }, 2);
		Assert.Equal(2, results.Count);
		Assert.Equal((0, 1L, 9L), results[0]);
		Assert.Equal((1, 2L, 9L), results[1]);
	}

	[Fact]
	public void Matches_ByRequiresIncreasedOrDecreasedDirection()
	{
		Assert.False(McpCompare.Matches(McpOp.Increased, 5, 7, null, 2));
		Assert.True(McpCompare.Matches(McpOp.Decreased, 5, 7, null, 2));
		Assert.False(McpCompare.Matches(McpOp.Decreased, 5, 7, null, 1));
	}
}
